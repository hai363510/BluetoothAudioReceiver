import html
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from typing import Dict, List, Mapping, Optional, Sequence, Tuple

from .player import Player, TransportState
from .util import format_upnp_time, parse_upnp_time, validate_media_url


DEVICE_TYPE = "urn:schemas-upnp-org:device:MediaRenderer:1"
AVT_TYPE = "urn:schemas-upnp-org:service:AVTransport:1"
RCS_TYPE = "urn:schemas-upnp-org:service:RenderingControl:1"
CM_TYPE = "urn:schemas-upnp-org:service:ConnectionManager:1"


class UpnpError(Exception):
    def __init__(self, code: int, description: str):
        super().__init__(description)
        self.code = code
        self.description = description


def _instance(args: Mapping[str, str]) -> None:
    try:
        if int(args.get("InstanceID", "-1")) != 0:
            raise ValueError
    except ValueError:
        raise UpnpError(718, "Invalid InstanceID")


def _title(metadata: str) -> str:
    if not metadata:
        return ""
    try:
        root = ET.fromstring(metadata)
        for element in root.iter():
            if element.tag.rsplit("}", 1)[-1] == "title":
                return element.text or ""
    except ET.ParseError:
        pass
    return ""


class AvTransportService:
    service_type = AVT_TYPE
    event_kind = "avt"

    def __init__(self, player: Player):
        self.player = player

    def invoke(self, action: str, args: Mapping[str, str]) -> Dict[str, str]:
        handler = getattr(self, "action_" + action, None)
        if handler is None:
            raise UpnpError(401, "Invalid Action")
        return handler(args)

    def action_SetAVTransportURI(self, args):
        _instance(args)
        try:
            uri = validate_media_url(args.get("CurrentURI", ""))
        except ValueError as exc:
            raise UpnpError(714, str(exc))
        metadata = args.get("CurrentURIMetaData", "")
        self.player.set_uri(uri, metadata, _title(metadata))
        return {}

    def action_Play(self, args):
        _instance(args)
        if args.get("Speed", "1") not in ("1", "1.0"):
            raise UpnpError(717, "Play speed not supported")
        if not self.player.snapshot().uri:
            raise UpnpError(701, "Transition not available")
        try:
            self.player.play()
        except RuntimeError as exc:
            raise UpnpError(701, str(exc))
        return {}

    def action_Pause(self, args):
        _instance(args)
        if self.player.snapshot().state not in (TransportState.PLAYING, TransportState.TRANSITIONING):
            raise UpnpError(701, "Transition not available")
        self.player.pause()
        return {}

    def action_Stop(self, args):
        _instance(args)
        # Some controllers (including MKV PiP) send Stop as a reset handshake
        # before SetAVTransportURI. Treat Stop as idempotent when no media is
        # loaded so the controller can continue with the new URI and Play.
        if not self.player.snapshot().uri:
            return {}
        self.player.stop()
        return {}

    def action_Seek(self, args):
        _instance(args)
        if args.get("Unit") not in ("REL_TIME", "ABS_TIME"):
            raise UpnpError(710, "Seek mode not supported")
        try:
            target = parse_upnp_time(args.get("Target", ""))
            self.player.seek(target)
        except ValueError as exc:
            raise UpnpError(711, str(exc))
        except RuntimeError as exc:
            raise UpnpError(710, str(exc))
        return {}

    def action_GetTransportInfo(self, args):
        _instance(args)
        state = self.player.snapshot().state.value
        return {"CurrentTransportState": state, "CurrentTransportStatus": "OK", "CurrentSpeed": "1"}

    def action_GetPositionInfo(self, args):
        _instance(args)
        state = self.player.snapshot()
        return {
            "Track": "1" if state.uri else "0",
            "TrackDuration": format_upnp_time(state.duration_ms),
            "TrackMetaData": state.metadata,
            "TrackURI": state.uri,
            "RelTime": format_upnp_time(state.position_ms),
            "AbsTime": format_upnp_time(state.position_ms),
            "RelCount": "2147483647",
            "AbsCount": "2147483647",
        }

    def action_GetMediaInfo(self, args):
        _instance(args)
        state = self.player.snapshot()
        return {
            "NrTracks": "1" if state.uri else "0",
            "MediaDuration": format_upnp_time(state.duration_ms),
            "CurrentURI": state.uri,
            "CurrentURIMetaData": state.metadata,
            "NextURI": "", "NextURIMetaData": "",
            "PlayMedium": "NETWORK", "RecordMedium": "NOT_IMPLEMENTED",
            "WriteStatus": "NOT_IMPLEMENTED",
        }

    def action_GetDeviceCapabilities(self, args):
        _instance(args)
        return {"PlayMedia": "NETWORK", "RecMedia": "NOT_IMPLEMENTED", "RecQualityModes": "NOT_IMPLEMENTED"}

    def action_GetTransportSettings(self, args):
        _instance(args)
        return {"PlayMode": "NORMAL", "RecQualityMode": "NOT_IMPLEMENTED"}

    def last_change(self) -> str:
        state = self.player.snapshot()
        values = {
            "TransportState": state.state.value,
            "TransportStatus": "OK",
            "CurrentTransportActions": self._actions(state.state),
            "AVTransportURI": state.uri,
            "CurrentTrackURI": state.uri,
            "CurrentTrack": "1" if state.uri else "0",
            "CurrentTrackDuration": format_upnp_time(state.duration_ms),
            "RelativeTimePosition": format_upnp_time(state.position_ms),
        }
        return _last_change("urn:schemas-upnp-org:metadata-1-0/AVT/", values)

    @staticmethod
    def _actions(state: TransportState) -> str:
        if state == TransportState.NO_MEDIA_PRESENT:
            return ""
        if state == TransportState.PLAYING:
            return "Stop,Pause,Seek"
        if state == TransportState.PAUSED_PLAYBACK:
            return "Play,Stop,Seek"
        return "Play,Stop,Seek"


class RenderingControlService:
    service_type = RCS_TYPE
    event_kind = "rcs"

    def __init__(self, player: Player):
        self.player = player

    def invoke(self, action: str, args: Mapping[str, str]) -> Dict[str, str]:
        handler = getattr(self, "action_" + action, None)
        if handler is None:
            raise UpnpError(401, "Invalid Action")
        return handler(args)

    @staticmethod
    def _channel(args):
        _instance(args)
        if args.get("Channel", "Master") != "Master":
            raise UpnpError(702, "Invalid channel")

    def action_GetVolume(self, args):
        self._channel(args)
        return {"CurrentVolume": str(self.player.snapshot().volume)}

    def action_SetVolume(self, args):
        self._channel(args)
        try:
            volume = int(args.get("DesiredVolume", ""))
        except ValueError:
            raise UpnpError(402, "Invalid Args")
        if not 0 <= volume <= 100:
            raise UpnpError(601, "Argument Value Out of Range")
        self.player.set_volume(volume)
        return {}

    def action_GetMute(self, args):
        self._channel(args)
        return {"CurrentMute": "1" if self.player.snapshot().muted else "0"}

    def action_SetMute(self, args):
        self._channel(args)
        value = args.get("DesiredMute", "").lower()
        if value not in ("0", "1", "false", "true"):
            raise UpnpError(402, "Invalid Args")
        self.player.set_mute(value in ("1", "true"))
        return {}

    def action_ListPresets(self, args):
        _instance(args)
        return {"CurrentPresetNameList": "FactoryDefaults"}

    def action_SelectPreset(self, args):
        _instance(args)
        if args.get("PresetName") != "FactoryDefaults":
            raise UpnpError(701, "Invalid Name")
        return {}

    def last_change(self) -> str:
        state = self.player.snapshot()
        return _last_change("urn:schemas-upnp-org:metadata-1-0/RCS/", {
            "Volume": str(state.volume), "Mute": "1" if state.muted else "0"
        }, channel=True)


class ConnectionManagerService:
    service_type = CM_TYPE
    event_kind = "cm"

    def __init__(self, player: Player):
        self.player = player

    def invoke(self, action: str, args: Mapping[str, str]) -> Dict[str, str]:
        handler = getattr(self, "action_" + action, None)
        if handler is None:
            raise UpnpError(401, "Invalid Action")
        return handler(args)

    def action_GetProtocolInfo(self, args):
        return {"Source": "", "Sink": "http-get:*:*:*"}

    def action_GetCurrentConnectionIDs(self, args):
        return {"ConnectionIDs": "0"}

    def action_GetCurrentConnectionInfo(self, args):
        try:
            if int(args.get("ConnectionID", "-1")) != 0:
                raise ValueError
        except ValueError:
            raise UpnpError(706, "Invalid Connection Reference")
        state = self.player.snapshot()
        return {
            "RcsID": "0", "AVTransportID": "0", "ProtocolInfo": "http-get:*:*:*",
            "PeerConnectionManager": "", "PeerConnectionID": "-1", "Direction": "Input",
            "Status": "OK" if state.uri else "Unknown",
        }

    def event_values(self) -> Dict[str, str]:
        return {"SourceProtocolInfo": "", "SinkProtocolInfo": "http-get:*:*:*", "CurrentConnectionIDs": "0"}


def _last_change(namespace: str, values: Mapping[str, str], channel: bool = False) -> str:
    root = ET.Element("Event", {"xmlns": namespace})
    instance = ET.SubElement(root, "InstanceID", {"val": "0"})
    for name, value in values.items():
        attributes = {"val": str(value)}
        if channel and name in ("Volume", "Mute"):
            attributes["channel"] = "Master"
        ET.SubElement(instance, name, attributes)
    return ET.tostring(root, encoding="unicode")


def device_description(name: str, uuid_value: str, base_url: str) -> str:
    services = (
        (AVT_TYPE, "urn:upnp-org:serviceId:AVTransport", "/upnp/avtransport/scpd.xml", "/upnp/avtransport/control", "/upnp/avtransport/event"),
        (RCS_TYPE, "urn:upnp-org:serviceId:RenderingControl", "/upnp/renderingcontrol/scpd.xml", "/upnp/renderingcontrol/control", "/upnp/renderingcontrol/event"),
        (CM_TYPE, "urn:upnp-org:serviceId:ConnectionManager", "/upnp/connectionmanager/scpd.xml", "/upnp/connectionmanager/control", "/upnp/connectionmanager/event"),
    )
    service_xml = "".join(
        "<service><serviceType>%s</serviceType><serviceId>%s</serviceId><SCPDURL>%s</SCPDURL><controlURL>%s</controlURL><eventSubURL>%s</eventSubURL></service>" % row
        for row in services
    )
    return """<?xml version="1.0" encoding="utf-8"?>
<root xmlns="urn:schemas-upnp-org:device-1-0">
 <specVersion><major>1</major><minor>0</minor></specVersion>
 <URLBase>{base}/</URLBase>
 <device><deviceType>{dtype}</deviceType><friendlyName>{name}</friendlyName>
 <manufacturer>Python DLNA Receiver</manufacturer><manufacturerURL>https://www.python.org/</manufacturerURL>
 <modelDescription>Python VLC DLNA MediaRenderer</modelDescription><modelName>DLNA Receiver</modelName>
 <modelNumber>0.1</modelNumber><serialNumber>{uuid}</serialNumber><UDN>uuid:{uuid}</UDN>
 <dlna:X_DLNADOC xmlns:dlna="urn:schemas-dlna-org:device-1-0">DMR-1.50</dlna:X_DLNADOC>
 <serviceList>{services}</serviceList></device></root>""".format(
        base=html.escape(base_url), dtype=DEVICE_TYPE, name=html.escape(name), uuid=uuid_value, services=service_xml
    )


# name -> [(argument name, direction, state variable)]
AVT_ACTIONS = {
    "SetAVTransportURI": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("CurrentURI", "in", "AVTransportURI"), ("CurrentURIMetaData", "in", "AVTransportURIMetaData")],
    "Play": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("Speed", "in", "TransportPlaySpeed")],
    "Pause": [("InstanceID", "in", "A_ARG_TYPE_InstanceID")],
    "Stop": [("InstanceID", "in", "A_ARG_TYPE_InstanceID")],
    "Seek": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("Unit", "in", "A_ARG_TYPE_SeekMode"), ("Target", "in", "A_ARG_TYPE_SeekTarget")],
    "GetTransportInfo": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("CurrentTransportState", "out", "TransportState"), ("CurrentTransportStatus", "out", "TransportStatus"), ("CurrentSpeed", "out", "TransportPlaySpeed")],
    "GetPositionInfo": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("Track", "out", "CurrentTrack"), ("TrackDuration", "out", "CurrentTrackDuration"), ("TrackMetaData", "out", "CurrentTrackMetaData"), ("TrackURI", "out", "CurrentTrackURI"), ("RelTime", "out", "RelativeTimePosition"), ("AbsTime", "out", "AbsoluteTimePosition"), ("RelCount", "out", "RelativeCounterPosition"), ("AbsCount", "out", "AbsoluteCounterPosition")],
    "GetMediaInfo": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("NrTracks", "out", "NumberOfTracks"), ("MediaDuration", "out", "CurrentMediaDuration"), ("CurrentURI", "out", "AVTransportURI"), ("CurrentURIMetaData", "out", "AVTransportURIMetaData"), ("NextURI", "out", "NextAVTransportURI"), ("NextURIMetaData", "out", "NextAVTransportURIMetaData"), ("PlayMedium", "out", "PlaybackStorageMedium"), ("RecordMedium", "out", "RecordStorageMedium"), ("WriteStatus", "out", "RecordMediumWriteStatus")],
    "GetDeviceCapabilities": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("PlayMedia", "out", "PossiblePlaybackStorageMedia"), ("RecMedia", "out", "PossibleRecordStorageMedia"), ("RecQualityModes", "out", "PossibleRecordQualityModes")],
    "GetTransportSettings": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("PlayMode", "out", "CurrentPlayMode"), ("RecQualityMode", "out", "CurrentRecordQualityMode")],
}
RCS_ACTIONS = {
    "GetVolume": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("Channel", "in", "A_ARG_TYPE_Channel"), ("CurrentVolume", "out", "Volume")],
    "SetVolume": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("Channel", "in", "A_ARG_TYPE_Channel"), ("DesiredVolume", "in", "Volume")],
    "GetMute": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("Channel", "in", "A_ARG_TYPE_Channel"), ("CurrentMute", "out", "Mute")],
    "SetMute": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("Channel", "in", "A_ARG_TYPE_Channel"), ("DesiredMute", "in", "Mute")],
    "ListPresets": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("CurrentPresetNameList", "out", "PresetNameList")],
    "SelectPreset": [("InstanceID", "in", "A_ARG_TYPE_InstanceID"), ("PresetName", "in", "A_ARG_TYPE_PresetName")],
}
RCS_VARIABLE_CONSTRAINTS = {
    "A_ARG_TYPE_Channel": {"allowed_values": ("Master",)},
    "Volume": {"allowed_range": ("0", "100", "1")},
    "A_ARG_TYPE_PresetName": {"allowed_values": ("FactoryDefaults",)},
}
CM_ACTIONS = {
    "GetProtocolInfo": [("Source", "out", "SourceProtocolInfo"), ("Sink", "out", "SinkProtocolInfo")],
    "GetCurrentConnectionIDs": [("ConnectionIDs", "out", "CurrentConnectionIDs")],
    "GetCurrentConnectionInfo": [("ConnectionID", "in", "A_ARG_TYPE_ConnectionID"), ("RcsID", "out", "A_ARG_TYPE_RcsID"), ("AVTransportID", "out", "A_ARG_TYPE_AVTransportID"), ("ProtocolInfo", "out", "A_ARG_TYPE_ProtocolInfo"), ("PeerConnectionManager", "out", "A_ARG_TYPE_ConnectionManager"), ("PeerConnectionID", "out", "A_ARG_TYPE_ConnectionID"), ("Direction", "out", "A_ARG_TYPE_Direction"), ("Status", "out", "A_ARG_TYPE_ConnectionStatus")],
}


def scpd_xml(actions: Mapping[str, Sequence[Tuple[str, str, str]]], evented: Sequence[str] = (),
             variable_constraints: Optional[Mapping[str, Mapping[str, Sequence[str]]]] = None) -> str:
    variables = {}
    for arguments in actions.values():
        for _, _, variable in arguments:
            variables[variable] = _variable_type(variable)
    for variable in evented:
        variables.setdefault(variable, _variable_type(variable))
    action_xml = []
    for name, arguments in actions.items():
        args = "".join("<argument><name>%s</name><direction>%s</direction><relatedStateVariable>%s</relatedStateVariable></argument>" % arg for arg in arguments)
        action_xml.append("<action><name>%s</name>%s</action>" % (name, "<argumentList>%s</argumentList>" % args if args else ""))
    evented_names = set(evented)
    constraints = variable_constraints or {}
    state_variables = []
    for name, data_type in variables.items():
        constraint = constraints.get(name, {})
        allowed_values = constraint.get("allowed_values")
        allowed_range = constraint.get("allowed_range")
        constraint_xml = ""
        if allowed_values:
            constraint_xml = "<allowedValueList>%s</allowedValueList>" % "".join(
                "<allowedValue>%s</allowedValue>" % html.escape(str(value))
                for value in allowed_values
            )
        elif allowed_range:
            minimum, maximum, step = allowed_range
            constraint_xml = (
                "<allowedValueRange><minimum>%s</minimum><maximum>%s</maximum>"
                "<step>%s</step></allowedValueRange>"
            ) % tuple(html.escape(str(value)) for value in (minimum, maximum, step))
        state_variables.append(
            "<stateVariable sendEvents=\"%s\"><name>%s</name><dataType>%s</dataType>%s</stateVariable>" %
            (("yes" if name in evented_names else "no"), name, data_type, constraint_xml)
        )
    state_xml = "".join(state_variables)
    return "<?xml version=\"1.0\"?><scpd xmlns=\"urn:schemas-upnp-org:service-1-0\"><specVersion><major>1</major><minor>0</minor></specVersion><actionList>%s</actionList><serviceStateTable>%s</serviceStateTable></scpd>" % ("".join(action_xml), state_xml)


def _variable_type(name: str) -> str:
    if name in ("A_ARG_TYPE_InstanceID", "CurrentTrack", "NumberOfTracks"):
        return "ui4"
    if name in ("Volume",):
        return "ui2"
    if name in ("Mute",):
        return "boolean"
    if "Counter" in name or name in ("A_ARG_TYPE_ConnectionID", "A_ARG_TYPE_RcsID", "A_ARG_TYPE_AVTransportID"):
        return "i4"
    return "string"
