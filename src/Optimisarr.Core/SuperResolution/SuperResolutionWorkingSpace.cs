namespace Optimisarr.Core.SuperResolution;

/// <summary>
/// The picture folders of one attempt, and whether the disk has room for more. The pictures in use are
/// part of the attempt's allowance, so they count as room; anything else on the disk does not, and that
/// includes a folder that could not be deleted.
/// </summary>
internal sealed class SuperResolutionWorkingSpace(
    string workspace, Func<long?> freeBytes, long reserveBytes, Action<string> delete)
{
    // Deleting and measuring take turns, or a picture could count as in use and as free space at once.
    private readonly Lock _turn = new();
    private readonly HashSet<string> _inUse = [];
    private readonly List<string> _finished = [];
    private bool _usedUpBeforeLastDeletion;

    public string Create(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(workspace, name)).FullName;
        lock (_turn) _inUse.Add(folder);
        return folder;
    }

    /// <summary>Deletes a folder, and any earlier one that another program still had a picture open in.</summary>
    public void Delete(string folder)
    {
        lock (_turn)
        {
            _usedUpBeforeLastDeletion = IsBelowReserve();
            _inUse.Remove(folder);
            _finished.Add(folder);
            _finished.RemoveAll(finished =>
            {
                delete(finished);
                return !Directory.Exists(finished);
            });
        }
    }

    /// <summary>
    /// The free space plus what the pictures in use take, or null when it cannot be read. A picture the
    /// engine saves between the two readings is in neither, which errs on the side of the reserve.
    /// </summary>
    public long? Room()
    {
        lock (_turn)
        {
            var inUse = _inUse.Sum(folder => new DirectoryInfo(folder).EnumerateFiles("*.png").Sum(picture => picture.Length));
            return freeBytes() + inUse;
        }
    }

    /// <summary>
    /// The disk is below its reserve, or was until the last folder was deleted. A picture lost to a full
    /// disk is often only noticed after that.
    /// </summary>
    public bool IsUsedUp()
    {
        lock (_turn) return _usedUpBeforeLastDeletion || IsBelowReserve();
    }

    private bool IsBelowReserve() => freeBytes() is { } left && left < reserveBytes;
}
