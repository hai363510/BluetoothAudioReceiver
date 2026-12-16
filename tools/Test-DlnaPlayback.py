"""Exercise the packaged receiver using loopback SSDP, SOAP and generated silence."""
import argparse
import html
import http.server
import json
from pathlib import Path
import queue
import socket
import subprocess
import threading
import time
import uuid
import wave
import xml.etree.ElementTree as ET
from urllib.request import ProxyHandler, Request, build_opener


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    output = args.output.resolve()
    data = Path(__file__).resolve().parents[1] / 'test-data' / ('playback-' + uuid.uuid4().hex)
    data.mkdir(parents=True)
    with wave.open(str(data / 'silence.wav'), 'wb') as stream:
        stream.setnchannels(1)
        stream.setsampwidth(2)
        stream.setframerate(8000)
        stream.writeframes(b'\0' * (8000 * 2 * 20))

    class Handler(http.server.SimpleHTTPRequestHandler):
        def __init__(self, *a, **kw):
            super().__init__(*a, directory=str(data), **kw)

        def log_message(self, *_):
            pass

    media = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Handler)
    threading.Thread(target=media.serve_forever, daemon=True).start()
    opener = build_opener(ProxyHandler({}))
    errors = (data / 'worker-stderr.log').open('w', encoding='utf-8')
    child = subprocess.Popen([str(output / 'runtime/dlna/DlnaWorker/DlnaWorker.exe'),
                              '--name', 'Local component test', '--host', '127.0.0.1', '--port', '0',
                              '--vlc', str(output / 'runtime/vlc/vlc.exe'), '--data-dir', str(data)],
                             stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=errors,
                             text=True, encoding='utf-8')
    events = queue.Queue()

    def read():
        for line in child.stdout:
            events.put(json.loads(line))

    reader = threading.Thread(target=read, daemon=True)
    reader.start()
    try:
        ready = events.get(timeout=20)
        assert ready['event'] == 'ready', ready
        with opener.open(ready['location'], timeout=5) as response:
            assert b'MediaRenderer' in response.read()
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
            probe.setsockopt(socket.IPPROTO_IP, socket.IP_MULTICAST_IF, socket.inet_aton('127.0.0.1'))
            probe.settimeout(3)
            probe.sendto(b'M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: "ssdp:discover"\r\nMX: 1\r\nST: urn:schemas-upnp-org:device:MediaRenderer:1\r\n\r\n', ('239.255.255.250', 1900))
            found = False
            deadline = time.monotonic() + 4
            while time.monotonic() < deadline:
                try:
                    reply, _ = probe.recvfrom(65535)
                except socket.timeout:
                    break
                if ready['location'].encode('ascii') in reply:
                    found = True
                    break
            assert found, 'Packaged receiver did not answer SSDP discovery'

        def action(name, values=None, service='avtransport'):
            service_type = 'urn:schemas-upnp-org:service:%s:1' % ('AVTransport' if service == 'avtransport' else 'RenderingControl')
            fields = dict(InstanceID='0', **(values or {}))
            body = '<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><u:%s xmlns:u="%s">%s</u:%s></s:Body></s:Envelope>' % (name, service_type, ''.join('<%s>%s</%s>' % (k, html.escape(v), k) for k, v in fields.items()), name)
            request = Request('http://127.0.0.1:%d/upnp/%s/control' % (ready['port'], service), data=body.encode('utf-8'),
                              headers={'Content-Type': 'text/xml', 'SOAPAction': '"%s#%s"' % (service_type, name)})
            with opener.open(request, timeout=12) as response:
                root = ET.fromstring(response.read())
            return {node.tag.rsplit('}', 1)[-1]: node.text for node in root.iter()}

        action('SetAVTransportURI', {'CurrentURI': 'http://127.0.0.1:%d/silence.wav' % media.server_port, 'CurrentURIMetaData': ''})
        action('Play', {'Speed': '1'})
        deadline = time.monotonic() + 10
        while action('GetTransportInfo').get('CurrentTransportState') != 'PLAYING':
            assert time.monotonic() < deadline, 'VLC did not reach PLAYING'
            time.sleep(0.2)
        action('SetVolume', {'Channel': 'Master', 'DesiredVolume': '30'}, 'renderingcontrol')
        assert action('GetVolume', {'Channel': 'Master'}, 'renderingcontrol')['CurrentVolume'] == '30'
        action('Pause')
        assert action('GetTransportInfo')['CurrentTransportState'] == 'PAUSED_PLAYBACK'
        action('Seek', {'Unit': 'REL_TIME', 'Target': '00:00:02'})
        action('Stop')
        assert action('GetTransportInfo')['CurrentTransportState'] == 'STOPPED'
        child.stdin.write('stop\n')
        child.stdin.flush()
        assert child.wait(timeout=10) == 0
        print('PASS: packaged SSDP discovery, HTTP description, VLC playback, volume, pause, seek, stop and worker exit')
    finally:
        if child.poll() is None:
            child.kill()
            child.wait(timeout=5)
        reader.join(timeout=5)
        child.stdin.close()
        child.stdout.close()
        errors.close()
        media.shutdown()
        media.server_close()


if __name__ == '__main__':
    main()
