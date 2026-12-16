import xml.etree.ElementTree as ET

import pytest

from receiver import TransportState
from receiver.upnp import (
    AVT_ACTIONS, AvTransportService, ConnectionManagerService, RenderingControlService,
    RCS_ACTIONS, RCS_VARIABLE_CONSTRAINTS, UpnpError, device_description, scpd_xml,
)
from conftest import FakePlayer


def test_device_and_scpd_are_valid_xml():
    device = ET.fromstring(device_description("Test & TV", "1234", "http://192.168.1.2:8000"))
    assert "MediaRenderer:1" in ET.tostring(device, encoding="unicode")
    scpd = ET.fromstring(scpd_xml(AVT_ACTIONS))
    assert "SetAVTransportURI" in ET.tostring(scpd, encoding="unicode")
    evented = scpd_xml(AVT_ACTIONS, ("LastChange",))
    assert '<stateVariable sendEvents="yes"><name>LastChange</name>' in evented


def test_transport_flow_and_metadata():
    player = FakePlayer()
    service = AvTransportService(player)
    metadata = '<DIDL-Lite xmlns:dc="http://purl.org/dc/elements/1.1/"><item><dc:title>A &amp; B</dc:title></item></DIDL-Lite>'
    service.invoke("SetAVTransportURI", {"InstanceID": "0", "CurrentURI": "https://example.test/a.mp4", "CurrentURIMetaData": metadata})
    assert player.state.title == "A & B"
    assert player.state.state == TransportState.STOPPED
    service.invoke("Play", {"InstanceID": "0", "Speed": "1"})
    assert service.invoke("GetTransportInfo", {"InstanceID": "0"})["CurrentTransportState"] == "PLAYING"
    service.invoke("Seek", {"InstanceID": "0", "Unit": "REL_TIME", "Target": "00:01:02"})
    assert player.state.position_ms == 62000
    position = service.invoke("GetPositionInfo", {"InstanceID": "0"})
    assert position["RelTime"] == "00:01:02"
    service.invoke("Pause", {"InstanceID": "0"})
    service.invoke("Stop", {"InstanceID": "0"})


def test_transport_rejects_unsafe_url_and_instance():
    service = AvTransportService(FakePlayer())
    with pytest.raises(UpnpError) as exc:
        service.invoke("SetAVTransportURI", {"InstanceID": "0", "CurrentURI": "file:///secret"})
    assert exc.value.code == 714
    with pytest.raises(UpnpError) as exc:
        service.invoke("GetTransportInfo", {"InstanceID": "3"})
    assert exc.value.code == 718


def test_stop_without_media_is_an_idempotent_success():
    player = FakePlayer()
    service = AvTransportService(player)
    assert service.invoke("Stop", {"InstanceID": "0"}) == {}
    assert player.state.state == TransportState.NO_MEDIA_PRESENT


def test_rendering_controls():
    player = FakePlayer()
    service = RenderingControlService(player)
    common = {"InstanceID": "0", "Channel": "Master"}
    assert service.invoke("GetVolume", common) == {"CurrentVolume": "25"}
    service.invoke("SetVolume", dict(common, DesiredVolume="80"))
    service.invoke("SetMute", dict(common, DesiredMute="1"))
    assert player.state.volume == 80
    assert player.state.muted is True
    assert "channel=\"Master\"" in service.last_change()
    with pytest.raises(UpnpError):
        service.invoke("SetVolume", dict(common, DesiredVolume="101"))


def test_rendering_control_scpd_declares_remote_volume_constraints():
    root = ET.fromstring(scpd_xml(
        RCS_ACTIONS, ("LastChange",), RCS_VARIABLE_CONSTRAINTS,
    ))
    namespace = {"s": "urn:schemas-upnp-org:service-1-0"}
    variables = {
        node.findtext("s:name", namespaces=namespace): node
        for node in root.findall("s:serviceStateTable/s:stateVariable", namespace)
    }
    channel_values = variables["A_ARG_TYPE_Channel"].findall(
        "s:allowedValueList/s:allowedValue", namespace
    )
    assert [value.text for value in channel_values] == ["Master"]
    volume_range = variables["Volume"].find("s:allowedValueRange", namespace)
    assert volume_range.findtext("s:minimum", namespaces=namespace) == "0"
    assert volume_range.findtext("s:maximum", namespaces=namespace) == "100"
    assert volume_range.findtext("s:step", namespaces=namespace) == "1"


def test_connection_manager():
    service = ConnectionManagerService(FakePlayer())
    assert service.invoke("GetProtocolInfo", {})["Sink"] == "http-get:*:*:*"
    assert service.invoke("GetCurrentConnectionInfo", {"ConnectionID": "0"})["Direction"] == "Input"
    with pytest.raises(UpnpError) as exc:
        service.invoke("GetCurrentConnectionInfo", {"ConnectionID": "2"})
    assert exc.value.code == 706
