"""Exercise the Windows SQLite backup against a live synthetic WAL, without SCM/UAC or production data."""
from contextlib import closing
import hashlib
import json
from pathlib import Path
import sqlite3
import subprocess
import tempfile

root = Path(__file__).resolve().parents[1]
script = root / 'scripts' / 'Backup-DmtInstallation.ps1'
with tempfile.TemporaryDirectory(prefix='DMT-online-backup-') as tmp:
    folder = Path(tmp)
    source = folder / 'live.sqlite'
    with closing(sqlite3.connect(source)) as live:
        live.execute('PRAGMA journal_mode=WAL')
        live.execute('PRAGMA wal_autocheckpoint=0')
        live.executescript('CREATE TABLE assets(id);CREATE TABLE snapshots(id,raw_json);CREATE TABLE software(name);PRAGMA user_version=1;')
        live.execute('INSERT INTO assets VALUES(1)')
        live.execute('INSERT INTO snapshots VALUES(?,?)', ('wal-only', b'original bytes'))
        live.execute('INSERT INTO software VALUES(?)', ('fixture',))
        live.commit()
        assert Path(str(source) + '-wal').stat().st_size > 0
        main_hash = hashlib.sha256(source.read_bytes()).hexdigest()
        wal_hash = hashlib.sha256(Path(str(source) + '-wal').read_bytes()).hexdigest()
        driver = folder / 'verify.ps1'
        driver.write_text('''param([string]$Script,[string]$Source,[string]$Destination)
    $ErrorActionPreference='Stop'
    $text=[IO.File]::ReadAllText($Script)
    $code=[regex]::Match($text,"(?s)@'(.*?)'@").Groups[1].Value
    Add-Type -TypeDefinition $code
    $result=[DmtOnlineBackup]::Run($Source,$Destination)
    $result | ConvertTo-Json -Compress
    ''', encoding='utf-8-sig')
        def invoke(shell,dest):
            quote=lambda value: "'"+str(value).replace("'","''")+"'"
            command='& { '+driver.read_text(encoding='utf-8-sig')+' } '+ ' '.join(map(quote,[script,source,dest]))
            return subprocess.run([shell,'-NoProfile','-NonInteractive','-Command',command],capture_output=True,text=True,timeout=60)
        for shell in ('powershell.exe', 'pwsh.exe'):
            dest = folder / (shell + '.sqlite')
            result = invoke(shell,dest)
            assert result.returncode == 0, result.stderr
            assert json.loads(result.stdout.strip()) == ['1', '1', '1', '1'], result.stdout
            with closing(sqlite3.connect(dest)) as backup:
                assert backup.execute('PRAGMA integrity_check').fetchone()[0] == 'ok'
                assert backup.execute('SELECT raw_json FROM snapshots').fetchone()[0] == b'original bytes'
                assert backup.execute('PRAGMA user_version').fetchone()[0] == 1
            assert hashlib.sha256(source.read_bytes()).hexdigest() == main_hash
            assert hashlib.sha256(Path(str(source) + '-wal').read_bytes()).hexdigest() == wal_hash
            print('PASS', shell, 'live WAL included, original bytes retained, source unchanged, schema preserved')
        live.execute('PRAGMA user_version=99')
        live.commit()
        result = invoke('powershell.exe',folder / 'unsupported.sqlite')
        assert result.returncode != 0 and not (folder / 'unsupported.sqlite').exists()
        print('PASS unsupported schema rejected before destination is opened')
        live.close()
