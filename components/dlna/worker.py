"""Private DLNA worker. JSON lines on stdout; lifecycle commands on stdin."""
import argparse
import asyncio
import json
import logging
import os
from pathlib import Path
import signal
import sys
import threading

from receiver import ReceiverApp, VlcProcessPlayer, choose_host, stable_uuid, configure_dlna_logging

EMIT_LOCK = threading.Lock()


def emit(event, **fields):
    with EMIT_LOCK:
        print(json.dumps(dict(event=event, **fields), ensure_ascii=True), flush=True)


def default_data():
    entry = Path(sys.executable).resolve() if getattr(sys, 'frozen', False) else Path(__file__).resolve()
    return entry.parent / 'data'


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--name', default='PC Video')
    parser.add_argument('--host', default=None)
    parser.add_argument('--port', type=int, default=27278)
    parser.add_argument('--vlc', type=Path, required=True)
    parser.add_argument('--data-dir', type=Path, default=default_data())
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args(argv)
    if not args.name.strip() or any(c in args.name for c in '\r\n\0'):
        parser.error('invalid device name')
    if not 0 <= args.port <= 65535:
        parser.error('invalid HTTP port')
    return args


async def run(args):
    if not args.vlc.is_file():
        raise FileNotFoundError('Bundled VLC is missing; use the full application package')
    host = choose_host(args.host)
    data = args.data_dir.resolve()
    data.mkdir(parents=True, exist_ok=True)
    configure_dlna_logging(data / 'logs')
    profile = data / 'vlc-profile'
    profile.mkdir(exist_ok=True)
    # Limit VLC's own config, index and cache files to the application data tree.
    os.environ['APPDATA'] = str(profile)
    os.environ['LOCALAPPDATA'] = str(profile)
    if args.check:
        emit('checked', host=host)
        return
    player = VlcProcessPlayer(fullscreen=True, vlc_path=str(args.vlc.resolve()),
                              vlc_args=['--ignore-config', '--no-save-config', '--no-media-library'])
    app = ReceiverApp(host, args.port, args.name.strip(), stable_uuid(host), player)
    stopped = asyncio.Event()
    loop = asyncio.get_running_loop()
    previous_state = [None]

    def changed():
        state = player.snapshot().state.value
        if state != previous_state[0]:
            previous_state[0] = state
            emit('state', state=state)

    player.add_listener(changed)

    def stdin_loop():
        try:
            for line in sys.stdin:
                if line.strip() == 'stop':
                    break
        finally:
            loop.call_soon_threadsafe(stopped.set)

    for sig in (signal.SIGINT, signal.SIGTERM):
        signal.signal(sig, lambda *_: loop.call_soon_threadsafe(stopped.set))
    try:
        await app.start()
        emit('ready', host=host, port=app.http.port, location=app.http.location)
        threading.Thread(target=stdin_loop, daemon=True, name='desktop-control').start()
        await stopped.wait()
    finally:
        await app.stop()
    emit('stopped')


def main():
    if hasattr(sys.stdout, 'reconfigure'):
        sys.stdout.reconfigure(encoding='utf-8')
        sys.stderr.reconfigure(encoding='utf-8')
    args = parse_args()
    try:
        asyncio.run(run(args))
        return 0
    except Exception as exc:
        logging.getLogger(__name__).exception('DLNA worker failed')
        emit('error', message=str(exc))
        return 1


if __name__ == '__main__':
    sys.exit(main())
