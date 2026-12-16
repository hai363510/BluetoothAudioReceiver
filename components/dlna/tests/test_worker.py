import json
import queue
import subprocess
import sys
import threading
from pathlib import Path
from urllib.request import ProxyHandler, Request, build_opener


def test_worker_ready_http_soap_and_graceful_shutdown(tmp_path):
    executable = tmp_path / 'vlc.exe'
    executable.write_bytes(b'')
    worker = Path(__file__).resolve().parents[1] / 'worker.py'
    process = subprocess.Popen([sys.executable, str(worker), '--host', '127.0.0.1', '--port', '0',
                                '--name', 'Test Video', '--vlc', str(executable),
                                '--data-dir', str(tmp_path / 'data')],
                               stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                               text=True, encoding='utf-8')
    events = queue.Queue()

    def read_events():
        for line in process.stdout:
            events.put(json.loads(line))

    reader = threading.Thread(target=read_events, daemon=True)
    reader.start()
    try:
        ready = events.get(timeout=20)
        assert ready['event'] == 'ready', ready
        opener = build_opener(ProxyHandler({}))
        with opener.open(ready['location'], timeout=5) as response:
            assert b'MediaRenderer' in response.read()
        body = b'<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><u:GetTransportInfo xmlns:u="urn:schemas-upnp-org:service:AVTransport:1"><InstanceID>0</InstanceID></u:GetTransportInfo></s:Body></s:Envelope>'
        request = Request('http://127.0.0.1:%d/upnp/avtransport/control' % ready['port'], data=body,
                          headers={'Content-Type': 'text/xml'}, method='POST')
        with opener.open(request, timeout=5) as response:
            assert b'NO_MEDIA_PRESENT' in response.read()
        process.stdin.write('stop\n')
        process.stdin.flush()
        assert process.wait(timeout=10) == 0
        assert events.get(timeout=5)['event'] == 'stopped'
    finally:
        if process.poll() is None:
            process.kill()
            process.wait(timeout=5)
        reader.join(timeout=5)
        process.stdin.close()
        process.stdout.close()
        process.stderr.close()
