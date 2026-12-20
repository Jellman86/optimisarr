"""Exercise always-on job logs, worker log delivery, name hiding, and restart persistence."""
import json
from pathlib import Path
import time

from .core import require, save


def start_capture(api):
    settings = api.request('/api/settings/logging')
    require(settings['level']['value'] in ('Normal', 'Verbose'), 'Logging settings did not return a valid level')
    return 'job-logs'


def validate_job_logs(job_pages, hidden_pages, server_page, *, require_sidecar, token=''):
    require(bool(job_pages), 'No jobs had logs to validate')
    total_server = 0
    total_sidecar = 0
    for item in job_pages:
        page = item['page']
        entries = page.get('entries') or []
        require(page.get('state') == 'Available' and entries, f"Job {item['jobId']} log is not available")
        server_entries = [e for e in entries if e.get('source') == 'Server']
        sidecar_entries = [e for e in entries if e.get('source') != 'Server']
        require(bool(server_entries), f"Job {item['jobId']} had no server log entries")
        total_server += len(server_entries)
        total_sidecar += len(sidecar_entries)
        if token:
            require(token not in json.dumps(page), f"Job {item['jobId']} log leaked the admin credential")
    if require_sidecar:
        require(total_sidecar > 0, 'No authenticated sidecar log entries were delivered to the server')
    for item in hidden_pages:
        stem = Path(item['relativePath']).stem if item.get('relativePath') else ''
        if len(stem) >= 4:
            blob = json.dumps(item['page'])
            require(stem.lower() not in blob.lower(), f"hideNames=true leaked job name {stem!r} for job {item['jobId']}")
    require(server_page.get('state') in ('Available', 'Empty'), 'Server log endpoint did not report a usable state')
    if token:
        require(token not in json.dumps(server_page), 'Server log leaked the admin credential')
    return {
        'jobs': len(job_pages),
        'serverEntries': total_server,
        'sidecarEntries': total_sidecar,
        'serverLogEntries': len(server_page.get('entries') or []),
    }


def collect_capture(api, _session_id, root, *, require_sidecar, restart):
    jobs = api.request('/api/jobs')
    normal_jobs = [j for j in jobs if j.get('jobType', 'Normal') == 'Normal'] or jobs
    require(bool(normal_jobs), 'No jobs were created during acceptance to inspect logs for')

    def read_all():
        pages = []
        for job in normal_jobs:
            page = api.request(f"/api/jobs/{job['id']}/log/entries?limit=500")
            pages.append({'jobId': job['id'], 'relativePath': job.get('relativePath') or '',
                          'workerName': job.get('workerName'), 'page': page})
        return pages

    # Give any recently finished sidecar a brief window to deliver its final log batch.
    deadline = time.monotonic() + (30 if require_sidecar else 5)
    job_pages = read_all()
    while time.monotonic() < deadline:
        has_all = all(item['page'].get('state') == 'Available' and item['page'].get('entries') for item in job_pages)
        has_sidecar = not require_sidecar or any(
            e.get('source') != 'Server' for item in job_pages for e in (item['page'].get('entries') or []))
        if has_all and has_sidecar:
            break
        time.sleep(0.5)
        job_pages = read_all()

    hidden_pages = [
        {'jobId': item['jobId'], 'relativePath': item['relativePath'],
         'page': api.request(f"/api/jobs/{item['jobId']}/log/entries?limit=500&hideNames=true")}
        for item in job_pages
    ]
    server_page = api.request('/api/logs/server/entries?limit=100')
    evidence = validate_job_logs(job_pages, hidden_pages, server_page,
                                 require_sidecar=require_sidecar, token=api.token)
    save(root / 'job-logs-acceptance.json', {'evidence': evidence, 'jobs': job_pages, 'server': server_page})

    first_id = job_pages[0]['jobId']
    before_entries = job_pages[0]['page']['entries']
    restart()
    recovered = api.request(f"/api/jobs/{first_id}/log/entries?limit=500")
    require(recovered.get('state') == 'Available', 'Job log was not available after abrupt restart')
    require(len(recovered.get('entries') or []) >= len(before_entries), 'Job log lost entries across abrupt restart')
    require((recovered.get('entries') or [])[:len(before_entries)] == before_entries,
            'Job log history changed after abrupt restart')
    return {**evidence, 'historySurvivesRestart': True}
