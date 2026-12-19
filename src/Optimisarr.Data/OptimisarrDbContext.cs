using Microsoft.EntityFrameworkCore;

namespace Optimisarr.Data;

public sealed class OptimisarrDbContext(DbContextOptions<OptimisarrDbContext> options, IFileReservationKeys? fileKeys = null,
    IJobActivitySink? activity = null) : DbContext(options)
{
    private readonly List<JobActivity> _unpublished = [];

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (activity is not null) optionsBuilder.AddInterceptors(JobActivityTransactionInterceptor.Instance);
    }

    /// <summary>
    /// Records a status change made with a set-based update, which the change tracker never sees.
    /// <paramref name="job"/> has already been reloaded.
    /// </summary>
    public void RecordJobTransition(Job job, JobStatus previous)
    {
        if (activity is null) return;
        var after = JobActivityReader.State(job);
        _unpublished.Add(new JobChanged(job.Id, job.ExecutionAttempt, after with { Status = previous, Error = null }, after));
        if (Database.CurrentTransaction is null) PublishActivity();
    }

    internal void PublishActivity()
    {
        if (_unpublished.Count == 0) return;
        var published = _unpublished.ToArray();
        _unpublished.Clear();
        activity?.Record(published);
    }

    internal void ForgetActivity() => _unpublished.Clear();

    private async Task<int> SaveAndRecordAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        if (activity is null) return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        // Anything still held belongs to a transaction that was abandoned without being rolled back.
        if (Database.CurrentTransaction is null) ForgetActivity();

        var workerIds = ChangeTracker.Entries<JobLease>().Where(entry => entry.State is EntityState.Added or EntityState.Modified)
            .Select(entry => entry.Entity.WorkerId).Distinct().ToArray();
        var workers = workerIds.Length == 0 ? []
            : await Workers.AsNoTracking().Where(worker => workerIds.Contains(worker.Id))
                .ToDictionaryAsync(worker => worker.Id, worker => new LeaseWorker(worker.Name, worker.ProtocolVersion), cancellationToken);
        var pending = JobActivityReader.Pending(this, workers);
        var credentialsChanged = JobActivityReader.ChangesCredentials(this);

        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        _unpublished.AddRange(pending.Select(read => read()));
        if (Database.CurrentTransaction is null) PublishActivity();
        if (credentialsChanged) activity.CredentialsChanged();
        return saved;
    }

    public Task<bool> IsFileReservedAsync(int mediaFileId, string[] paths, CancellationToken token = default)
    {
        var keys = ResolveFileReservationKeys(mediaFileId, paths);
        return DedupeFileClaims.AsNoTracking().AnyAsync(c => keys.Contains(c.Key), token);
    }

    internal IReadOnlyList<string> ResolveFileReservationKeys(int mediaFileId, string[] paths) =>
        fileKeys?.Resolve(mediaFileId, paths) ?? DedupeJobReservations.LexicalKeys(mediaFileId, paths);

    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        ChangeTracker.DetectChanges();
        var admissionJobs = DedupeJobReservations.PendingJobs(this);
        var checkAdmission = admissionJobs.Length != 0 || DedupeJobReservations.HasPendingLease(this);
        foreach (var entry in ChangeTracker.Entries<JobLease>().Where(e => e.State == EntityState.Added && e.Entity.ExecutionAttempt == 0))
        {
            var job = ChangeTracker.Entries<Job>().FirstOrDefault(j => j.Entity.Id == entry.Entity.JobId)?.Entity;
            if (job is not null) entry.Entity.ExecutionAttempt = job.ExecutionAttempt;
        }
        var transitions = ChangeTracker.Entries<Job>()
            .Where(entry => entry.State == EntityState.Modified
                && entry.Property(job => job.Status).IsModified)
            .Select(entry => (entry.Entity, Previous: entry.Property(job => job.Status).OriginalValue))
            .Where(entry => entry.Entity.Status != entry.Previous)
            .ToArray();
        var archives = ChangeTracker.Entries<Job>()
            .Where(entry => entry.State == EntityState.Modified && entry.Property(j => j.AttemptHistoryJson).IsModified)
            .Select(entry => (entry.Entity, Previous: entry.Property(j => j.AttemptHistoryJson).OriginalValue)).ToArray();
        var leases = ChangeTracker.Entries<JobLease>()
            .Where(entry => entry.State == EntityState.Added || entry.State == EntityState.Modified
                && (entry.Property(lease => lease.State).IsModified || entry.Property(lease => lease.Stage).IsModified
                    || entry.Property(lease => lease.DeliveredSha256).IsModified || entry.Property(lease => lease.VerificationEvidenceJson).IsModified))
            .Select(entry => entry.Entity).ToArray();
        var replacements = ChangeTracker.Entries<Replacement>()
            .Where(entry => entry.State == EntityState.Added || entry.State == EntityState.Modified && entry.Property(r => r.Status).IsModified)
            .Select(entry => entry.Entity).ToArray();
        if (!checkAdmission && transitions.Length == 0 && archives.Length == 0 && leases.Length == 0 && replacements.Length == 0)
        {
            return await SaveAndRecordAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        // Reserve SQLite's write transaction before reading capture counters. Reuse an outer
        // operational transaction so its events and cap reservations commit together.
        await using var write = await BeginDiagnosticWriteAsync(cancellationToken);
        // The same SQLite write reservation serializes job/lease admission with dedupe preparation.
        // Keep this at the persistence boundary so retries and disposable jobs cannot bypass it.
        if (checkAdmission) await DedupeJobReservations.ValidateAsync(this, admissionJobs, cancellationToken);
        var nowUtc = DateTimeOffset.UtcNow;
        foreach (var (job, previous) in archives)
            await DiagnosticEventCapture.AppendArchivedAttemptsAsync(this, job, previous, nowUtc, cancellationToken);
        foreach (var (job, previous) in transitions)
            await DiagnosticEventCapture.AppendJobTransitionAsync(this, job, previous, nowUtc, cancellationToken);
        foreach (var lease in leases)
            await DiagnosticEventCapture.AppendLeaseAsync(this, lease, nowUtc, cancellationToken);
        foreach (var replacement in replacements)
            await DiagnosticEventCapture.AppendReplacementAsync(this, replacement, nowUtc, cancellationToken);
        var saved = await SaveAndRecordAsync(acceptAllChangesOnSuccess, cancellationToken);
        await write.CommitAsync(cancellationToken);
        return saved;
    }

    public async Task<DiagnosticWriteScope> BeginDiagnosticWriteAsync(CancellationToken token = default) =>
        new(Database.CurrentTransaction is null ? await Database.BeginTransactionAsync(token) : null);

    public DbSet<AppSetting> AppSettings => Set<AppSetting>();

    public DbSet<Library> Libraries => Set<Library>();

    public DbSet<MediaFile> MediaFiles => Set<MediaFile>();

    public DbSet<Job> Jobs => Set<Job>();

    public DbSet<Replacement> Replacements => Set<Replacement>();

    public DbSet<ActivityWatcher> ActivityWatchers => Set<ActivityWatcher>();

    public DbSet<NotificationTarget> NotificationTargets => Set<NotificationTarget>();

    public DbSet<ArrConnection> ArrConnections => Set<ArrConnection>();

    public DbSet<Exclusion> Exclusions => Set<Exclusion>();

    public DbSet<Worker> Workers => Set<Worker>();

    public DbSet<JobLease> JobLeases => Set<JobLease>();

    public DbSet<DiagnosticCaptureSession> DiagnosticCaptureSessions => Set<DiagnosticCaptureSession>();

    public DbSet<DiagnosticWorkerReceipt> DiagnosticWorkerReceipts => Set<DiagnosticWorkerReceipt>();

    public DbSet<DiagnosticEvent> DiagnosticEvents => Set<DiagnosticEvent>();

    public DbSet<ExactDuplicateScan> ExactDuplicateScans => Set<ExactDuplicateScan>();
    public DbSet<ExactFileFingerprint> ExactFileFingerprints => Set<ExactFileFingerprint>();
    public DbSet<ExactDuplicateObservation> ExactDuplicateObservations => Set<ExactDuplicateObservation>();
    public DbSet<ExactDuplicateScanLibrary> ExactDuplicateScanLibraries => Set<ExactDuplicateScanLibrary>();
    public DbSet<ExactDuplicateReviewDecision> ExactDuplicateReviewDecisions => Set<ExactDuplicateReviewDecision>();

    public DbSet<DedupeAction> DedupeActions => Set<DedupeAction>();
    public DbSet<DedupeActionFile> DedupeActionFiles => Set<DedupeActionFile>();
    public DbSet<DedupeFileClaim> DedupeFileClaims => Set<DedupeFileClaim>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DedupeAction>(entity =>
        {
            entity.HasKey(action => action.Id);
            entity.Property(action => action.Contract).IsRequired().HasMaxLength(80);
            entity.Property(action => action.Retention).IsRequired().HasMaxLength(24);
            entity.Property(action => action.ReviewKey).IsRequired().HasMaxLength(64);
            entity.Property(action => action.ScopeKey).IsRequired().HasMaxLength(64);
            entity.Property(action => action.PlanHash).IsRequired().HasMaxLength(64);
            entity.Property(action => action.State).HasConversion<string>().HasMaxLength(24);
            entity.Property(action => action.AttentionReason).HasMaxLength(512);
            entity.HasIndex(action => new { action.LibraryId, action.State });
        });
        modelBuilder.Entity<DedupeActionFile>(entity =>
        {
            entity.HasKey(file => new { file.ActionId, file.MediaFileId });
            entity.Property(file => file.Root).IsRequired().HasMaxLength(4096);
            entity.Property(file => file.Path).IsRequired().HasMaxLength(4096);
            entity.Property(file => file.QuarantinePath).HasMaxLength(4096);
            entity.Property(file => file.Identity).IsRequired().HasMaxLength(160);
            entity.Property(file => file.Sha256).IsRequired().HasMaxLength(64);
            entity.HasIndex(file => file.MediaFileId);
            entity.HasIndex(file => file.QuarantinePath).IsUnique();
            entity.HasOne<DedupeAction>().WithMany().HasForeignKey(file => file.ActionId).OnDelete(DeleteBehavior.Restrict);
            entity.ToTable(table => table.HasCheckConstraint("CK_DedupeActionFiles_RollbackPath",
                "(IsKeeper = 1 AND QuarantinePath IS NULL) OR (IsKeeper = 0 AND QuarantinePath IS NOT NULL)"));
        });
        modelBuilder.Entity<DedupeFileClaim>(entity =>
        {
            entity.HasKey(claim => claim.Key);
            entity.Property(claim => claim.Key).HasMaxLength(80);
            entity.HasOne<DedupeAction>().WithMany().HasForeignKey(claim => claim.ActionId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ExactDuplicateScan>(entity =>
        {
            entity.HasKey(scan => scan.Id);
            entity.Property(scan => scan.Root).IsRequired().HasMaxLength(4096);
            entity.Property(scan => scan.ScopeSignature).IsRequired().HasMaxLength(64);
            entity.Property(scan => scan.State).HasConversion<string>().HasMaxLength(24);
            entity.Property(scan => scan.Error).HasMaxLength(512);
            entity.HasIndex(scan => scan.ActiveSlot).IsUnique();
            entity.HasIndex(scan => scan.LibraryId).IsUnique();
            entity.HasOne<Library>().WithMany().HasForeignKey(scan => scan.LibraryId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ExactFileFingerprint>(entity =>
        {
            entity.HasKey(file => file.MediaFileId);
            entity.Property(file => file.Root).IsRequired().HasMaxLength(4096);
            entity.Property(file => file.Path).IsRequired().HasMaxLength(4096);
            entity.Property(file => file.Identity).HasMaxLength(160);
            entity.Property(file => file.Contract).IsRequired().HasMaxLength(80);
            entity.Property(file => file.Sha256).IsRequired().HasMaxLength(64);
            entity.HasOne<MediaFile>().WithMany().HasForeignKey(file => file.MediaFileId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ExactDuplicateObservation>(entity =>
        {
            entity.HasKey(file => new { file.ScanId, file.MediaFileId });
            entity.Property(file => file.Path).IsRequired().HasMaxLength(4096);
            entity.Property(file => file.RelativePath).IsRequired().HasMaxLength(4096);
            entity.Property(file => file.Sha256).IsRequired().HasMaxLength(64);
            entity.HasOne<ExactDuplicateScan>().WithMany().HasForeignKey(file => file.ScanId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(file => file.Root).IsRequired().HasMaxLength(4096);
            entity.Property(file => file.Identity).HasMaxLength(160);
            entity.HasIndex(file => new { file.ScanId, file.SizeBytes, file.Sha256 });
        });
        modelBuilder.Entity<ExactDuplicateScanLibrary>(entity =>
        {
            entity.HasKey(s => new { s.ScanId, s.LibraryId });
            entity.Property(s => s.Root).IsRequired().HasMaxLength(4096);
            entity.Property(s => s.Name).IsRequired().HasMaxLength(512);
            entity.Property(s => s.MediaType).IsRequired().HasMaxLength(24);
            // Retain the selected-root snapshot if a secondary library is deleted. Its report
            // becomes stale instead of silently shrinking the reviewed scope.
            entity.HasOne<ExactDuplicateScan>().WithMany().HasForeignKey(s => s.ScanId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ExactDuplicateReviewDecision>(entity =>
        {
            entity.HasKey(d => new { d.LibraryId, d.ScopeKey, d.Sha256, d.SizeBytes });
            entity.Property(d => d.ScopeKey).IsRequired().HasMaxLength(64);
            entity.Property(d => d.Sha256).IsRequired().HasMaxLength(64);
            entity.Property(d => d.ReviewKey).IsRequired().HasMaxLength(64);
            entity.Property(d => d.Choice).IsRequired().HasMaxLength(12);
            entity.Property(d => d.KeepIds).IsRequired().HasMaxLength(4096);
            entity.HasOne<Library>().WithMany().HasForeignKey(d => d.LibraryId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AppSetting>(entity =>
        {
            entity.HasKey(setting => setting.Key);
            entity.Property(setting => setting.Key).HasMaxLength(160);
            entity.Property(setting => setting.Value).IsRequired();
        });

        modelBuilder.Entity<DiagnosticCaptureSession>(entity =>
        {
            entity.HasKey(session => session.Id);
            entity.Property(session => session.RetentionDays).HasDefaultValue(7);
            entity.Property(session => session.FailureRetentionDays).HasDefaultValue(30);
            entity.Property(session => session.MaximumBytes).HasDefaultValue(4L * 1024 * 1024);
            entity.HasIndex(session => session.StartedAt);
        });

        modelBuilder.Entity<DiagnosticWorkerReceipt>(entity =>
        {
            entity.HasKey(receipt => new { receipt.SessionId, receipt.WorkerId });
            entity.HasOne<DiagnosticCaptureSession>().WithMany().HasForeignKey(receipt => receipt.SessionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DiagnosticEvent>(entity =>
        {
            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.ReasonCode).IsRequired().HasMaxLength(64);
            entity.Property(entry => entry.PreviousStatus).HasMaxLength(32);
            entity.Property(entry => entry.CurrentStatus).IsRequired().HasMaxLength(32);
            entity.Property(entry => entry.Source).IsRequired().HasMaxLength(16).HasDefaultValue("Server");
            entity.Property(entry => entry.DetailsJson).HasMaxLength(4096);
            entity.HasIndex(entry => new { entry.SessionId, entry.JobId, entry.Id });
            entity.HasIndex(entry => new { entry.SessionId, entry.WorkerId, entry.InstanceId, entry.SourceSequence }).IsUnique();
            entity.HasOne<DiagnosticCaptureSession>()
                .WithMany()
                .HasForeignKey(entry => entry.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Library>(entity =>
        {
            entity.HasKey(library => library.Id);
            entity.Property(library => library.Name).IsRequired().HasMaxLength(160);
            entity.Property(library => library.Path).IsRequired().HasMaxLength(1024);
            entity.HasIndex(library => library.Path).IsUnique();
            entity.Property(library => library.MediaType).HasConversion<string>().HasMaxLength(32);
            entity.Property(library => library.RuleProfile).HasConversion<string>().HasMaxLength(32);
            entity.Property(library => library.HdrHandling).HasConversion<string>().HasMaxLength(32);
            entity.Property(library => library.NoiseReduction).HasConversion<string>().HasMaxLength(16);
            entity.Property(library => library.LastAutoDedupeOutcome).HasConversion<string>().HasMaxLength(24);
            entity.Property(library => library.ImageDownscaleMode).HasConversion<string>().HasMaxLength(32);
            entity.Property(library => library.ContentTune).HasConversion<string>().HasMaxLength(32);
            entity.Property(library => library.WorkPlacement).HasConversion<string>().HasMaxLength(32);
            entity.Property(library => library.SuperResolutionQualityCheck).HasConversion<string>().HasMaxLength(32);
            entity.Property(library => library.SuperResolutionEngine).HasMaxLength(32);
            entity.Property(library => library.SuperResolutionModel).HasMaxLength(64);
            entity.Property(library => library.TargetVideoCodec).HasMaxLength(64);
            entity.Property(library => library.TargetContainer).HasMaxLength(32);
            entity.Property(library => library.ExcludePaths).HasMaxLength(2048);
            entity.Property(library => library.EncoderPreset).HasMaxLength(32);
            entity.Property(library => library.AudioTargetCodec).HasMaxLength(32);
            entity.Property(library => library.KeepAudioLanguages).HasMaxLength(256);
            entity.Property(library => library.KeepSubtitleLanguages).HasMaxLength(256);
            entity.Property(library => library.TargetImageFormat).HasMaxLength(32);
            entity.Property(library => library.TargetFolder).HasMaxLength(1024);
        });

        modelBuilder.Entity<MediaFile>(entity =>
        {
            entity.HasKey(file => file.Id);
            entity.Property(file => file.Path).IsRequired().HasMaxLength(1024);
            entity.HasIndex(file => file.Path).IsUnique();
            entity.Property(file => file.RelativePath).HasMaxLength(1024);
            entity.Property(file => file.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(file => file.MediaKind).HasConversion<string>().HasMaxLength(32);
            entity.Property(file => file.Container).HasMaxLength(32);
            entity.Property(file => file.VideoCodec).HasMaxLength(64);
            entity.Property(file => file.VideoProfile).HasMaxLength(64);
            entity.Property(file => file.FieldOrder).HasMaxLength(32);
            entity.Property(file => file.PixelFormat).HasMaxLength(32);
            entity.Property(file => file.AudioCodecs).HasMaxLength(256);
            entity.Property(file => file.AudioLanguages).HasMaxLength(256);
            entity.Property(file => file.SubtitleLanguages).HasMaxLength(512);
            entity.Property(file => file.AudioTrackBytes).HasMaxLength(Optimisarr.Core.Queue.TrackSizes.MaxStoredLength);
            entity.Property(file => file.SubtitleTrackBytes).HasMaxLength(Optimisarr.Core.Queue.TrackSizes.MaxStoredLength);
            entity.Property(file => file.TrimOnlyTagRefusal).HasMaxLength(512);
            entity.Property(file => file.Mp4TagRefusal).HasMaxLength(512);

            // Removing a library removes its inventory; orphan media files make no sense.
            entity.HasOne(file => file.Library)
                .WithMany(library => library.MediaFiles)
                .HasForeignKey(file => file.LibraryId)
                .OnDelete(DeleteBehavior.Cascade);
            // Serves both a library filter (leftmost prefix) and the inventory list's order-by-path,
            // so a large library pages without a table sort.
            entity.HasIndex(file => new { file.LibraryId, file.RelativePath });
        });

        modelBuilder.Entity<Job>(entity =>
        {
            entity.HasKey(job => job.Id);
            entity.Property(job => job.PerceptualSearchJson).HasMaxLength(262144);
            entity.Property(job => job.SoundtrackSearchJson).HasMaxLength(1048576);
            entity.Property(job => job.SkippedQualitySearches).HasConversion<string>().HasMaxLength(128);
            entity.ToTable(t => t.HasCheckConstraint("CK_Jobs_PerceptualSearch", """
                (AdaptiveAudioBitrateKbps IS NULL OR AdaptiveAudioBitrateKbps BETWEEN 8 AND 512)
                AND (AdaptiveImageQuality IS NULL OR AdaptiveImageQuality BETWEEN 0 AND 100)
                AND (PerceptualSearchJson IS NULL OR length(PerceptualSearchJson) <= 262144)
                """));
            entity.Property<long>("QueueEnqueuedUtcTicks").HasComputedColumnSql(SqliteUtcTicks.For("EnqueuedAt"));
            entity.Property<long>("QueueEffectiveUtcTicks").HasComputedColumnSql(SqliteUtcTicks.For("COALESCE(FinishedAt, EnqueuedAt)"));
            entity.HasIndex("Type", "Priority", "QueueEnqueuedUtcTicks", "Id").IsDescending(false, true, false, false);
            entity.HasIndex("Type", "QueueEffectiveUtcTicks");
            entity.Property(job => job.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(job => job.Type).HasConversion<string>().HasMaxLength(16);
            entity.Property(job => job.FailureCategory).HasConversion<string>().HasMaxLength(32);
            entity.Property(job => job.VerifiedSourceSha256).HasMaxLength(64);
            entity.Property(job => job.VerifiedOutputSha256).HasMaxLength(64);
            entity.Property(job => job.WorkOutputPath).HasMaxLength(1024);
            entity.Property(job => job.VideoEncoder).HasMaxLength(64);
            entity.Property(job => job.AdaptiveVideoQualityEncoder).HasMaxLength(64);
            entity.Property(job => job.EnqueueReason).HasMaxLength(512);
            entity.Property(job => job.VideoQualityMode).HasMaxLength(16);
            entity.Property(job => job.SuperResolutionRun).HasMaxLength(128);
            entity.Property(job => job.VmafModel).HasMaxLength(64);
            entity.Property(job => job.RequestedRuleProfile).HasConversion<string>().HasMaxLength(32);

            // Deleting a media file (e.g. via its library) removes its jobs too.
            entity.HasOne(job => job.MediaFile)
                .WithMany()
                .HasForeignKey(job => job.MediaFileId)
                .OnDelete(DeleteBehavior.Cascade);

            // The scheduler queries by status and orders by priority then enqueue time.
            entity.HasIndex(job => job.Status);
            entity.HasIndex(job => new { job.Priority, job.EnqueuedAt });
            entity.HasIndex(job => job.CalibrationSessionId);
        });

        modelBuilder.Entity<Replacement>(entity =>
        {
            entity.HasKey(replacement => replacement.Id);
            entity.Property(replacement => replacement.OriginalSha256).HasMaxLength(64);
            entity.Property(replacement => replacement.OutputSha256).HasMaxLength(64);
            entity.Property(replacement => replacement.OriginalPath).IsRequired().HasMaxLength(1024);
            entity.Property(replacement => replacement.QuarantinePath).IsRequired().HasMaxLength(1024);
            entity.Property(replacement => replacement.FinalPath).IsRequired().HasMaxLength(1024);
            entity.Property(replacement => replacement.Status).HasConversion<string>().HasMaxLength(32);

            // A replacement records destructive moves; keep it even if the job row is
            // removed, so quarantine and rollback history is never silently lost.
            entity.HasOne(replacement => replacement.Job)
                .WithMany()
                .HasForeignKey(replacement => replacement.JobId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(replacement => replacement.Status);
        });

        modelBuilder.Entity<ActivityWatcher>(entity =>
        {
            entity.HasKey(watcher => watcher.Id);
            entity.Property(watcher => watcher.Name).IsRequired().HasMaxLength(160);
            entity.Property(watcher => watcher.Type).HasConversion<string>().HasMaxLength(32);
            entity.Property(watcher => watcher.BaseUrl).IsRequired().HasMaxLength(1024);
            entity.Property(watcher => watcher.ApiToken).HasMaxLength(512);
        });

        modelBuilder.Entity<NotificationTarget>(entity =>
        {
            entity.HasKey(target => target.Id);
            entity.Property(target => target.Name).IsRequired().HasMaxLength(160);
            entity.Property(target => target.Type).HasConversion<string>().HasMaxLength(32);
            entity.Property(target => target.Url).IsRequired().HasMaxLength(1024);
            entity.Property(target => target.Token).HasMaxLength(512);
        });

        modelBuilder.Entity<ArrConnection>(entity =>
        {
            entity.HasKey(connection => connection.Id);
            entity.Property(connection => connection.Name).IsRequired().HasMaxLength(160);
            entity.Property(connection => connection.Type).HasConversion<string>().HasMaxLength(32);
            entity.Property(connection => connection.BaseUrl).IsRequired().HasMaxLength(1024);
            entity.Property(connection => connection.ApiKey).HasMaxLength(512);
            entity.Property(connection => connection.WebhookSecretFingerprint).HasMaxLength(64);
            entity.Property(connection => connection.RemotePathPrefix).HasMaxLength(1024);
            entity.Property(connection => connection.LocalPathPrefix).HasMaxLength(1024);
            entity.Property(connection => connection.WebhookLastOutcome).HasConversion<string>().HasMaxLength(32);
            entity.Property(connection => connection.WebhookLastDetail).HasMaxLength(1024);
        });

        modelBuilder.Entity<Exclusion>(entity =>
        {
            entity.HasKey(exclusion => exclusion.Id);
            entity.Property(exclusion => exclusion.Path).IsRequired().HasMaxLength(1024);
            // One exclusion per file; the unique path is also what makes an exclusion durable
            // across re-scans and library re-adds.
            entity.HasIndex(exclusion => exclusion.Path).IsUnique();
            entity.Property(exclusion => exclusion.RelativePath).HasMaxLength(1024);
            entity.Property(exclusion => exclusion.Reason).HasMaxLength(512);
            entity.Property(exclusion => exclusion.Source).HasConversion<string>().HasMaxLength(32);
            entity.HasIndex(exclusion => exclusion.LibraryId);
        });

        modelBuilder.Entity<Worker>(entity =>
        {
            entity.HasKey(worker => worker.Id);
            entity.Property(worker => worker.Name).IsRequired().HasMaxLength(160);
            entity.Property(worker => worker.OperatingSystem).HasMaxLength(32);
            entity.Property(worker => worker.Architecture).HasMaxLength(32);
            entity.Property(worker => worker.VideoEncoders).HasMaxLength(1024);
            entity.Property(worker => worker.PerceptualCapabilitiesJson).HasMaxLength(4096);
            entity.ToTable(t => t.HasCheckConstraint("CK_Workers_PerceptualCapabilities", """
                "PerceptualCapabilitiesJson" IS NULL OR
                (length("PerceptualCapabilitiesJson") <= 4096 AND json_valid("PerceptualCapabilitiesJson"))
                """));
            entity.Property(worker => worker.HardwareDecoders).HasMaxLength(1024);
            entity.Property(worker => worker.Vmaf).HasConversion<string>().HasMaxLength(32);
            // A SHA-256 hex fingerprint is always 64 characters; the credential itself is never stored.
            entity.Property(worker => worker.CredentialFingerprint).HasMaxLength(64);
            entity.Property(worker => worker.LastProblem).HasMaxLength(512);
            // Every authenticated worker call arrives with a credential and no id, so the
            // fingerprint is the lookup key. Unique because two workers must never share one.
            entity.HasIndex(worker => worker.CredentialFingerprint).IsUnique();
        });

        modelBuilder.Entity<JobLease>(entity =>
        {
            entity.HasKey(lease => lease.Id);
            entity.Property(lease => lease.State).HasConversion<string>().HasMaxLength(32);
            entity.Property(lease => lease.OutputExtension).HasMaxLength(8);
            entity.Property(lease => lease.ResultUploadPath).HasMaxLength(4096);
            entity.Property(lease => lease.ResultUploadBinding).HasMaxLength(64);
            entity.Property(lease => lease.PerceptualSearchStateJson).HasMaxLength(262144);
            entity.ToTable(t => t.HasCheckConstraint("CK_JobLeases_PerceptualSearch", """
                "PerceptualSearchStateJson" IS NULL OR
                (length("PerceptualSearchStateJson") <= 262144 AND json_valid("PerceptualSearchStateJson"))
                """));
            entity.ToTable(t => t.HasCheckConstraint("CK_JobLeases_ResultUpload", """
                ("ResultUploadGeneration" IS NULL AND "ResultUploadPath" IS NULL AND "ResultUploadBinding" IS NULL AND "ResultUploadSealedBytes" IS NULL)
                OR ("ResultUploadGeneration" IS NOT NULL AND "ResultUploadPath" IS NOT NULL AND "ResultUploadBinding" IS NOT NULL
                    AND ("ResultUploadSealedBytes" IS NULL OR "ResultUploadSealedBytes" >= 0))
                """));
            entity.Property(lease => lease.Stage).HasConversion<string>().HasMaxLength(32);
            entity.Property(lease => lease.EndReason).HasConversion<string>().HasMaxLength(32);
            entity.Property(lease => lease.HandbackFailure).HasMaxLength(Optimisarr.Core.Workers.WorkerHandbackFailure.MaxLength);
            entity.Property<long>("AcquiredUtcTicks").HasComputedColumnSql(SqliteUtcTicks.For("AcquiredAt"));
            entity.HasIndex("JobId", "AcquiredUtcTicks", "Id");
            entity.Property(lease => lease.QualitySourceSha256).HasMaxLength(64);
            entity.Property(lease => lease.QualityCandidateSha256).HasMaxLength(64);
            entity.Property(lease => lease.DeliveredSha256).HasMaxLength(64);
            entity.Property(lease => lease.HardwareDecoder).HasMaxLength(32);

            // Removing a job removes its leases; a lease without a job claims nothing.
            entity.HasOne(lease => lease.Job)
                .WithMany()
                .HasForeignKey(lease => lease.JobId)
                .OnDelete(DeleteBehavior.Cascade);

            // A worker row is kept after revocation for the audit trail, so its leases are kept too
            // rather than cascading away the record of what it once held.
            entity.HasOne(lease => lease.Worker)
                .WithMany()
                .HasForeignKey(lease => lease.WorkerId)
                .OnDelete(DeleteBehavior.Restrict);

            // Two workers must never hold the same job. Enforced in the schema rather than trusted
            // to the claim path, so a race or a future call site cannot produce a second holder.
            entity.HasIndex(lease => lease.JobId)
                .IsUnique()
                .HasFilter("\"State\" = 'Held'");

            entity.HasIndex(lease => lease.WorkerId);
        });
    }
}
