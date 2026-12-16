import asyncio
import logging
import signal

from .server import UpnpHttpServer
from .ssdp import SsdpServer


class ReceiverApp:
    def __init__(self, host: str, port: int, name: str, uuid_value: str, player):
        self.player = player
        self.http = UpnpHttpServer(host, port, name, uuid_value, player)
        self.ssdp = None
        self.uuid = uuid_value
        self.log = logging.getLogger(__name__)

    async def start(self) -> None:
        await self.http.start()
        self.ssdp = SsdpServer(self.http.host, self.http.location, self.uuid)
        try:
            await self.ssdp.start()
        except Exception:
            await self.http.stop()
            raise
        add_listener = getattr(self.player, "add_listener", None)
        if add_listener:
            add_listener(self.http.signal_player_change)
        self.log.info("DLNA receiver is available as %s", self.http.location)

    async def stop(self) -> None:
        if self.ssdp:
            await self.ssdp.stop()
            self.ssdp = None
        await self.http.stop()
        self.player.close()

    async def run(self) -> None:
        await self.start()
        stopped = asyncio.Event()
        loop = asyncio.get_running_loop()
        registered = []
        for sig in (signal.SIGINT, signal.SIGTERM):
            try:
                loop.add_signal_handler(sig, stopped.set)
                registered.append(sig)
            except (NotImplementedError, RuntimeError):
                pass
        try:
            await stopped.wait()
        finally:
            for sig in registered:
                loop.remove_signal_handler(sig)
            await self.stop()
