import asyncio
import logging
import random
import socket
from typing import Dict, Tuple

from .upnp import AVT_TYPE, CM_TYPE, DEVICE_TYPE, RCS_TYPE


SSDP_ADDRESS = ("239.255.255.250", 1900)
ROOT_DEVICE = "upnp:rootdevice"


def parse_ssdp(data: bytes) -> Tuple[str, Dict[str, str]]:
    text = data.decode("iso-8859-1", "replace").replace("\r\n", "\n")
    lines = text.split("\n")
    first = lines[0].strip()
    headers: Dict[str, str] = {}
    for line in lines[1:]:
        if ":" in line:
            name, value = line.split(":", 1)
            headers[name.strip().upper()] = value.strip()
    return first, headers


class _Protocol(asyncio.DatagramProtocol):
    def __init__(self, owner):
        self.owner = owner

    def datagram_received(self, data, addr):
        self.owner.datagram_received(data, addr)

    def error_received(self, exc):
        self.owner.log.debug("SSDP socket error: %s", exc)


class SsdpServer:
    def __init__(self, host: str, location: str, uuid_value: str, max_age: int = 1800):
        self.host = host
        self.location = location
        self.uuid = uuid_value
        self.max_age = max_age
        self.log = logging.getLogger(__name__)
        self.transport = None
        self._alive_task = None
        self._response_tasks = set()
        udn = "uuid:" + uuid_value
        self.targets = [
            (ROOT_DEVICE, "%s::%s" % (udn, ROOT_DEVICE)),
            (udn, udn),
            (DEVICE_TYPE, "%s::%s" % (udn, DEVICE_TYPE)),
            (AVT_TYPE, "%s::%s" % (udn, AVT_TYPE)),
            (RCS_TYPE, "%s::%s" % (udn, RCS_TYPE)),
            (CM_TYPE, "%s::%s" % (udn, CM_TYPE)),
        ]

    async def start(self) -> None:
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM, socket.IPPROTO_UDP)
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        try:
            # SSDP searches are sent to the multicast address rather than the
            # interface's unicast address, so receive them on every local IPv4
            # address and select the advertised interface via membership below.
            sock.bind(("", SSDP_ADDRESS[1]))
            membership = socket.inet_aton(SSDP_ADDRESS[0]) + socket.inet_aton(self.host)
            sock.setsockopt(socket.IPPROTO_IP, socket.IP_ADD_MEMBERSHIP, membership)
            sock.setsockopt(socket.IPPROTO_IP, socket.IP_MULTICAST_IF, socket.inet_aton(self.host))
            sock.setblocking(False)
            loop = asyncio.get_running_loop()
            self.transport, _ = await loop.create_datagram_endpoint(lambda: _Protocol(self), sock=sock)
        except Exception:
            sock.close()
            raise
        self.send_notify("ssdp:alive")
        self._alive_task = asyncio.create_task(self._alive_loop())

    async def stop(self) -> None:
        if not self.transport:
            return
        self.send_notify("ssdp:byebye")
        await asyncio.sleep(0.05)
        if self._alive_task:
            self._alive_task.cancel()
            await asyncio.gather(self._alive_task, return_exceptions=True)
        for task in self._response_tasks:
            task.cancel()
        await asyncio.gather(*self._response_tasks, return_exceptions=True)
        self.transport.close()
        self.transport = None

    async def _alive_loop(self) -> None:
        while True:
            await asyncio.sleep(max(30, self.max_age // 2))
            self.send_notify("ssdp:alive")

    def datagram_received(self, data: bytes, addr) -> None:
        first, headers = parse_ssdp(data)
        self.log.debug("SSDP datagram %s from %s", first, addr[0])
        if first.upper() != "M-SEARCH * HTTP/1.1":
            return
        if headers.get("MAN", "").strip('"').lower() != "ssdp:discover":
            return
        search_target = headers.get("ST", "")
        matches = self.targets if search_target.lower() == "ssdp:all" else [row for row in self.targets if row[0].lower() == search_target.lower()]
        if not matches:
            return
        try:
            delay = random.uniform(0, min(float(headers.get("MX", "1")), 1.0))
        except ValueError:
            delay = 0
        task = asyncio.create_task(self._respond_after(delay, addr, matches))
        self._response_tasks.add(task)
        task.add_done_callback(self._response_tasks.discard)

    async def _respond_after(self, delay, addr, matches) -> None:
        await asyncio.sleep(delay)
        for target, usn in matches:
            lines = [
                "HTTP/1.1 200 OK", "CACHE-CONTROL: max-age=%d" % self.max_age,
                "EXT:", "LOCATION: %s" % self.location,
                "SERVER: Python/3 UPnP/1.0 DLNAReceiver/0.1", "ST: %s" % target,
                "USN: %s" % usn, "", "",
            ]
            if self.transport:
                self.transport.sendto("\r\n".join(lines).encode("ascii"), addr)

    def send_notify(self, nts: str) -> None:
        if not self.transport:
            return
        for target, usn in self.targets:
            lines = [
                "NOTIFY * HTTP/1.1", "HOST: 239.255.255.250:1900",
                "NT: %s" % target, "NTS: %s" % nts, "USN: %s" % usn,
            ]
            if nts == "ssdp:alive":
                lines[2:2] = ["CACHE-CONTROL: max-age=%d" % self.max_age,
                              "LOCATION: %s" % self.location,
                              "SERVER: Python/3 UPnP/1.0 DLNAReceiver/0.1"]
            lines.extend(["", ""])
            self.transport.sendto("\r\n".join(lines).encode("ascii"), SSDP_ADDRESS)
