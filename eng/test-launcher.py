"""Verify the paired native tool without contacting GitHub."""
import os, subprocess, sys, tempfile
from pathlib import Path

app = Path(sys.argv[1]).resolve()
tool = app.parent.parent / ('chats-migrate-' + app.parent.name + app.suffix)
env = dict(os.environ, CHATS_MIGRATE_PATH=str(tool))
def cli(*args, ok=True):
    r = subprocess.run([app, 'migrate', '--offline', *args], env=env, capture_output=True, text=True, timeout=20)
    assert (r.returncode == 0) == ok, (r.stdout, r.stderr)
    return (r.stdout + r.stderr).strip()

assert cli('--version') == subprocess.check_output([app, '--version'], text=True).strip()
subprocess.run([sys.executable, 'eng/test-migration.py', app, '--launcher', '--sqlite'], env=env, check=True)
with tempfile.TemporaryDirectory() as tmp:
    broken = Path(tmp) / tool.name
    broken.write_bytes(b'not the matching tool')
    env['CHATS_MIGRATE_PATH'] = str(broken)
    assert 'SHA256' in cli('--version', ok=False)
    assert '--analyze' in subprocess.check_output([app, 'migrate', '--help'], env=env, text=True)
print('PASS offline help, exact pairing, corrupt tool rejected')
