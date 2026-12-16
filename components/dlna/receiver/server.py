import asyncio
import ipaddress
import logging
import socket
import time
import uuid
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from typing import Dict, Mapping, Optional
from urllib.parse import urlparse

from aiohttp import ClientSession, ClientTimeout, web

from .upnp import (
    AVT_ACTIONS, CM_ACTIONS, RCS_ACTIONS, AvTransportService,
    ConnectionManagerService, RCS_VARIABLE_CONSTRAINTS, RenderingControlService, UpnpError,
    device_description, scpd_xml,
)


SOAP_ENV = "http://schemas.xmlsoap.org/soap/envelope/"
EVENT_NS = "urn:schemas-upnp-org:event-1-0"


@dataclass
class Subscription:
    sid: str
    callback: str
    service_key: str
    expires_at: float
    sequence: int = 0


class UpnpHttpServer:
    def __init__(self, host: str, port: int, name: str, uuid_value: str, player):
        self.host = host
        self.requested_port = port
        self.port = port
        self.name = name
        self.uuid = uuid_value
        self.player = player
        self.log = logging.getLogger(__name__)
        self.services = {
            "avtransport": AvTransportService(player),
            "renderingcontrol": RenderingControlService(player),
            "connectionmanager": ConnectionManagerService(player),
        }
        self.action_specs = {
            "avtransport": AVT_ACTIONS,
            "renderingcontrol": RCS_ACTIONS,
            "connectionmanager": CM_ACTIONS,
        }
        self.evented_variables = {
            "avtransport": ("LastChange",),
            "renderingcontrol": ("LastChange",),
            "connectionmanager": ("SourceProtocolInfo", "SinkProtocolInfo", "CurrentConnectionIDs"),
        }
        self.variable_constraints = {
            "renderingcontrol": RCS_VARIABLE_CONSTRAINTS,
        }
        self.subscriptions: Dict[str, Subscription] = {}
        self._runner: Optional[web.AppRunner] = None
        self._session: Optional[ClientSession] = None
        self._loop = None
        self._notify_pending = False
        self._notify_task = None
        self._cleanup_task = None
        self._running = False

    @property
    def base_url(self) -> str:
        return "http://%s:%d" % (self.host, self.port)

    @property
    def location(self) -> str:
        return self.base_url + "/device.xml"

    async def start(self) -> None:
        self._loop = asyncio.get_running_loop()
        app = web.Application()
        app.router.add_get("/device.xml", self._device)
        for key in self.services:
            app.router.add_get("/upnp/%s/scpd.xml" % key, self._scpd)
            app.router.add_post("/upnp/%s/control" % key, self._control)
            app.router.add_route("SUBSCRIBE", "/upnp/%s/event" % key, self._subscribe)
            app.router.add_route("UNSUBSCRIBE", "/upnp/%s/event" % key, self._unsubscribe)
        self._runner = web.AppRunner(app, access_log=None)
        await self._runner.setup()
        site = web.TCPSite(self._runner, self.host, self.requested_port)
        await site.start()
        sockets = getattr(site, "_server").sockets
        self.port = sockets[0].getsockname()[1]
        self._session = ClientSession(timeout=ClientTimeout(total=5))
        self._running = True
        self._cleanup_task = asyncio.create_task(self._subscription_cleanup_loop())

    async def stop(self) -> None:
        self._running = False
        tasks = [task for task in (self._notify_task, self._cleanup_task) if task]
        for task in tasks:
            task.cancel()
        if tasks:
            await asyncio.gather(*tasks, return_exceptions=True)
        self._notify_task = None
        self._cleanup_task = None
        self._notify_pending = False
        if self._session:
            await self._session.close()
            self._session = None
        if self._runner:
            await self._runner.cleanup()
            self._runner = None
        self.subscriptions.clear()

    def signal_player_change(self) -> None:
        if self._loop is None or not self._running:
            return
        self._loop.call_soon_threadsafe(self._schedule_notify)

    def _schedule_notify(self) -> None:
        if not self._notify_pending:
            self._notify_pending = True
            self._notify_task = asyncio.create_task(self._delayed_notify())

    async def _delayed_notify(self) -> None:
        await asyncio.sleep(0.25)
        self._notify_pending = False
        await self.notify_changes()

    async def _device(self, request):
        text = device_description(self.name, self.uuid, self.base_url)
        return web.Response(text=text, content_type="text/xml", charset="utf-8")

    async def _scpd(self, request):
        key = request.match_info["key"] if "key" in request.match_info else _path_key(request.path)
        text = scpd_xml(
            self.action_specs[key], self.evented_variables[key],
            self.variable_constraints.get(key),
        )
        return web.Response(text=text, content_type="text/xml", charset="utf-8")

    async def _control(self, request):
        key = _path_key(request.path)
        try:
            raw = await request.text()
            action, args = _parse_soap(raw)
            self.log.debug("UPnP action %s.%s from %s", key, action, request.remote)
            if action not in ("GetPositionInfo", "GetTransportInfo", "GetMediaInfo", "GetVolume", "GetMute"):
                self.log.info("UPnP control %s.%s from %s", key, action, request.remote)
            result = self.services[key].invoke(action, args)
            body = _soap_response(self.services[key].service_type, action, result)
            return web.Response(body=body, content_type="text/xml", charset="utf-8",
                                headers={"EXT": ""})
        except UpnpError as exc:
            self.log.warning("UPnP action rejected: code=%s detail=%s", exc.code, exc.description)
            return web.Response(status=500, body=_soap_fault(exc.code, exc.description),
                                content_type="text/xml", charset="utf-8")
        except (ET.ParseError, ValueError, KeyError) as exc:
            self.log.debug("invalid SOAP request: %s", exc)
            return web.Response(status=500, body=_soap_fault(402, "Invalid Args"),
                                content_type="text/xml", charset="utf-8")
        except Exception:
            self.log.exception("SOAP action failed")
            return web.Response(status=500, body=_soap_fault(501, "Action Failed"),
                                content_type="text/xml", charset="utf-8")

    async def _subscribe(self, request):
        key = _path_key(request.path)
        sid = request.headers.get("SID")
        timeout = _timeout_seconds(request.headers.get("TIMEOUT", "Second-1800"))
        now = time.monotonic()
        self._purge_expired(now)
        if sid:
            subscription = self.subscriptions.get(sid)
            if not subscription or subscription.service_key != key or request.headers.get("CALLBACK"):
                return web.Response(status=412)
            subscription.expires_at = now + timeout
        else:
            callback = _callback_url(request.headers.get("CALLBACK", ""))
            if request.headers.get("NT", "").lower() != "upnp:event" or not callback:
                return web.Response(status=412)
            if not await self._safe_callback(callback, request.remote):
                return web.Response(status=412, text="callback must resolve to the local network")
            sid = "uuid:" + str(uuid.uuid4())
            subscription = Subscription(sid, callback, key, now + timeout)
            self.subscriptions[sid] = subscription
            asyncio.create_task(self._notify(subscription))
        return web.Response(status=200, headers={"SID": sid, "TIMEOUT": "Second-%d" % timeout})

    async def _unsubscribe(self, request):
        key = _path_key(request.path)
        sid = request.headers.get("SID", "")
        subscription = self.subscriptions.get(sid)
        if (not subscription or subscription.service_key != key or
                request.headers.get("CALLBACK") or request.headers.get("NT")):
            return web.Response(status=412)
        del self.subscriptions[sid]
        return web.Response(status=200)

    async def _safe_callback(self, callback: str, requester: Optional[str]) -> bool:
        parsed = urlparse(callback)
        if parsed.scheme != "http" or not parsed.hostname:
            return False
        try:
            address = await asyncio.get_running_loop().run_in_executor(None, socket.gethostbyname, parsed.hostname)
            callback_ip = ipaddress.ip_address(address)
            requester_ip = ipaddress.ip_address(requester) if requester else None
            return (callback_ip == requester_ip or (callback_ip.is_loopback and ipaddress.ip_address(self.host).is_loopback)) and not callback_ip.is_multicast
        except (OSError, ValueError):
            return False

    def _purge_expired(self, now: Optional[float] = None) -> None:
        now = time.monotonic() if now is None else now
        expired = [sid for sid, sub in self.subscriptions.items() if sub.expires_at <= now]
        for sid in expired:
            del self.subscriptions[sid]

    async def _subscription_cleanup_loop(self) -> None:
        while True:
            await asyncio.sleep(30)
            self._purge_expired()

    async def notify_changes(self) -> None:
        self._purge_expired()
        await asyncio.gather(*(self._notify(sub) for sub in list(self.subscriptions.values())),
                             return_exceptions=True)

    async def _notify(self, subscription: Subscription) -> None:
        if self._session is None or subscription.sid not in self.subscriptions:
            return
        service = self.services[subscription.service_key]
        if subscription.service_key == "connectionmanager":
            values = service.event_values()
        else:
            values = {"LastChange": service.last_change()}
        body = _event_body(values)
        headers = {
            "CONTENT-TYPE": 'text/xml; charset="utf-8"', "NT": "upnp:event", "NTS": "upnp:propchange",
            "SID": subscription.sid, "SEQ": str(subscription.sequence),
        }
        try:
            async with self._session.request("NOTIFY", subscription.callback, data=body, headers=headers) as response:
                if response.status >= 400:
                    self.log.debug("event callback returned HTTP %s", response.status)
            subscription.sequence = (subscription.sequence + 1) % 4294967296
        except Exception as exc:
            self.log.debug("event callback failed: %s", exc)


def _path_key(path: str) -> str:
    return path.split("/")[2]


def _parse_soap(raw: str):
    root = ET.fromstring(raw)
    body = root.find("{%s}Body" % SOAP_ENV)
    if body is None or len(body) != 1:
        raise ValueError("SOAP body must contain one action")
    action_node = body[0]
    action = action_node.tag.rsplit("}", 1)[-1]
    return action, {child.tag.rsplit("}", 1)[-1]: child.text or "" for child in action_node}


def _soap_response(service_type: str, action: str, values: Mapping[str, str]) -> bytes:
    envelope = ET.Element("{%s}Envelope" % SOAP_ENV, {"{%s}encodingStyle" % SOAP_ENV: "http://schemas.xmlsoap.org/soap/encoding/"})
    body = ET.SubElement(envelope, "{%s}Body" % SOAP_ENV)
    response = ET.SubElement(body, "{%s}%sResponse" % (service_type, action))
    for name, value in values.items():
        ET.SubElement(response, name).text = str(value)
    return ET.tostring(envelope, encoding="utf-8", xml_declaration=True)


def _soap_fault(code: int, description: str) -> bytes:
    envelope = ET.Element("{%s}Envelope" % SOAP_ENV)
    body = ET.SubElement(envelope, "{%s}Body" % SOAP_ENV)
    fault = ET.SubElement(body, "{%s}Fault" % SOAP_ENV)
    ET.SubElement(fault, "faultcode").text = "s:Client"
    ET.SubElement(fault, "faultstring").text = "UPnPError"
    detail = ET.SubElement(fault, "detail")
    error = ET.SubElement(detail, "UPnPError", {"xmlns": "urn:schemas-upnp-org:control-1-0"})
    ET.SubElement(error, "errorCode").text = str(code)
    ET.SubElement(error, "errorDescription").text = description
    return ET.tostring(envelope, encoding="utf-8", xml_declaration=True)


def _event_body(values: Mapping[str, str]) -> bytes:
    root = ET.Element("{%s}propertyset" % EVENT_NS)
    for name, value in values.items():
        prop = ET.SubElement(root, "{%s}property" % EVENT_NS)
        ET.SubElement(prop, name).text = str(value)
    return ET.tostring(root, encoding="utf-8", xml_declaration=True)


def _callback_url(value: str) -> str:
    value = value.strip()
    if len(value) >= 3 and value.startswith("<") and value.endswith(">"):
        return value[1:-1]
    return ""


def _timeout_seconds(value: str) -> int:
    if value.lower() == "infinite":
        return 86400
    try:
        seconds = int(value.split("-", 1)[1])
    except (IndexError, ValueError):
        seconds = 1800
    return max(60, min(seconds, 86400))
