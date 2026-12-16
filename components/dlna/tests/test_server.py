import asyncio
import xml.etree.ElementTree as ET

import aiohttp
import pytest
from aiohttp import web

from receiver import UpnpHttpServer
from conftest import FakePlayer


def soap(action, service, args):
    values = "".join("<%s>%s</%s>" % (key, value, key) for key, value in args.items())
    return '<?xml version="1.0"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><u:%s xmlns:u="%s">%s</u:%s></s:Body></s:Envelope>' % (action, service, values, action)


@pytest.mark.asyncio
async def test_http_description_and_soap_flow():
    player = FakePlayer()
    server = UpnpHttpServer("127.0.0.1", 0, "Test Renderer", "abcd", player)
    await server.start()
    try:
        async with aiohttp.ClientSession() as session:
            async with session.get(server.location) as response:
                assert response.status == 200
                assert "Test Renderer" in await response.text()
            url = server.base_url + "/upnp/avtransport/control"
            service = server.services["avtransport"].service_type
            body = soap("SetAVTransportURI", service, {"InstanceID": "0", "CurrentURI": "https://example.test/a.mp4", "CurrentURIMetaData": ""})
            async with session.post(url, data=body) as response:
                assert response.status == 200
            body = soap("Play", service, {"InstanceID": "0", "Speed": "1"})
            async with session.post(url, data=body) as response:
                assert response.status == 200
            body = soap("GetTransportInfo", service, {"InstanceID": "0"})
            async with session.post(url, data=body) as response:
                text = await response.text()
                assert response.status == 200
                assert "PLAYING" in text
    finally:
        await server.stop()


@pytest.mark.asyncio
async def test_http_rendering_control_exposes_and_sets_remote_volume():
    player = FakePlayer()
    server = UpnpHttpServer("127.0.0.1", 0, "Test Renderer", "abcd", player)
    await server.start()
    try:
        async with aiohttp.ClientSession() as session:
            scpd_url = server.base_url + "/upnp/renderingcontrol/scpd.xml"
            async with session.get(scpd_url) as response:
                text = await response.text()
                assert response.status == 200
                assert "<minimum>0</minimum>" in text
                assert "<maximum>100</maximum>" in text
                assert "<allowedValue>Master</allowedValue>" in text

            service = server.services["renderingcontrol"].service_type
            body = soap("SetVolume", service, {
                "InstanceID": "0", "Channel": "Master", "DesiredVolume": "37",
            })
            control_url = server.base_url + "/upnp/renderingcontrol/control"
            async with session.post(control_url, data=body) as response:
                assert response.status == 200
            assert player.state.volume == 37
    finally:
        await server.stop()


@pytest.mark.asyncio
async def test_soap_fault():
    server = UpnpHttpServer("127.0.0.1", 0, "Test", "abcd", FakePlayer())
    await server.start()
    try:
        service = server.services["avtransport"].service_type
        body = soap("NoSuchAction", service, {"InstanceID": "0"})
        async with aiohttp.ClientSession() as session:
            async with session.post(server.base_url + "/upnp/avtransport/control", data=body) as response:
                text = await response.text()
                assert response.status == 500
                assert "401" in text
    finally:
        await server.stop()


@pytest.mark.asyncio
async def test_advertised_action_responses_match_their_scpd_contracts():
    server = UpnpHttpServer("127.0.0.1", 0, "Test", "abcd", FakePlayer())
    await server.start()
    cases = (
        ("avtransport", "Stop", {"InstanceID": "0"}),
        ("avtransport", "GetTransportInfo", {"InstanceID": "0"}),
        ("avtransport", "GetPositionInfo", {"InstanceID": "0"}),
        ("avtransport", "GetMediaInfo", {"InstanceID": "0"}),
        ("avtransport", "GetDeviceCapabilities", {"InstanceID": "0"}),
        ("avtransport", "GetTransportSettings", {"InstanceID": "0"}),
        ("renderingcontrol", "GetVolume", {"InstanceID": "0", "Channel": "Master"}),
        ("renderingcontrol", "GetMute", {"InstanceID": "0", "Channel": "Master"}),
        ("renderingcontrol", "ListPresets", {"InstanceID": "0"}),
        ("connectionmanager", "GetProtocolInfo", {}),
        ("connectionmanager", "GetCurrentConnectionIDs", {}),
        ("connectionmanager", "GetCurrentConnectionInfo", {"ConnectionID": "0"}),
    )
    try:
        async with aiohttp.ClientSession() as session:
            for key, action, args in cases:
                service = server.services[key].service_type
                body = soap(action, service, args)
                url = server.base_url + "/upnp/%s/control" % key
                async with session.post(url, data=body) as response:
                    text = await response.text()
                    assert response.status == 200, (key, action, text)
                    assert response.headers["Content-Type"].startswith("text/xml")
                    root = ET.fromstring(text)
                    action_response = next(
                        node for node in root.iter()
                        if node.tag.rsplit("}", 1)[-1] == action + "Response"
                    )
                    actual_fields = [node.tag.rsplit("}", 1)[-1] for node in action_response]
                    expected_fields = [
                        name for name, direction, _variable in server.action_specs[key][action]
                        if direction == "out"
                    ]
                    assert actual_fields == expected_fields, (key, action)
    finally:
        await server.stop()


@pytest.mark.asyncio
async def test_event_subscription_and_unsubscribe():
    notifications = []

    async def callback(request):
        notifications.append((dict(request.headers), await request.text()))
        return web.Response()

    callback_app = web.Application()
    callback_app.router.add_route("NOTIFY", "/events", callback)
    runner = web.AppRunner(callback_app)
    await runner.setup()
    site = web.TCPSite(runner, "127.0.0.1", 0)
    await site.start()
    callback_port = site._server.sockets[0].getsockname()[1]

    server = UpnpHttpServer("127.0.0.1", 0, "Test", "abcd", FakePlayer())
    await server.start()
    try:
        event_url = server.base_url + "/upnp/renderingcontrol/event"
        headers = {"CALLBACK": "<http://127.0.0.1:%d/events>" % callback_port, "NT": "upnp:event", "TIMEOUT": "Second-120"}
        async with aiohttp.ClientSession() as session:
            async with session.request("SUBSCRIBE", event_url, headers=headers) as response:
                assert response.status == 200
                sid = response.headers["SID"]
            await asyncio.sleep(0.05)
            assert notifications
            assert "LastChange" in notifications[0][1]
            async with session.request("SUBSCRIBE", event_url, headers={"SID": sid, "TIMEOUT": "Second-180"}) as response:
                assert response.status == 200
            async with session.request("UNSUBSCRIBE", event_url, headers={"SID": sid}) as response:
                assert response.status == 200
    finally:
        await server.stop()
        await runner.cleanup()
