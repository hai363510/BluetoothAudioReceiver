import ipaddress
import locale
import os
import re
import socket
import subprocess
import uuid
from typing import Optional
from urllib.parse import urlparse


TIME_RE = re.compile(r"^(?P<hours>\d+):(?P<minutes>[0-5]\d):(?P<seconds>[0-5]\d)(?:\.(?P<fraction>\d+))?$")
IPV4_RE = re.compile(r"\b(?:\d{1,3}\.){3}\d{1,3}\b")
RFC1918_NETWORKS = tuple(ipaddress.ip_network(value) for value in (
    "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16",
))


def _windows_ipconfig_candidates():
    if os.name != "nt":
        return []
    executable = os.path.join(os.environ.get("SystemRoot", r"C:\Windows"),
                              "System32", "ipconfig.exe")
    try:
        output = subprocess.check_output(
            [executable], stderr=subprocess.DEVNULL,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        ).decode(locale.getpreferredencoding(False), errors="ignore")
    except (OSError, subprocess.SubprocessError):
        return []

    candidates = []
    section = ""
    virtual_words = ("virtual", "vmware", "vethernet", "loopback", "docker")
    for line in output.splitlines():
        if line and not line[0].isspace():
            section = line.lower()
        if "ipv4" not in line.lower():
            continue
        match = IPV4_RE.search(line)
        if match:
            score = 250 - (200 if any(word in section for word in virtual_words) else 0)
            candidates.append((score, match.group(0)))
    return candidates


def choose_host(explicit: Optional[str] = None) -> str:
    """Return the IPv4 address used for the advertised HTTP LOCATION."""
    if explicit:
        try:
            address = ipaddress.ip_address(explicit)
        except ValueError as exc:
            raise ValueError("--host must be an IPv4 address") from exc
        if address.version != 4 or address.is_unspecified or address.is_multicast:
            raise ValueError("--host must be a usable unicast IPv4 address")
        return explicit

    candidates = []

    # A unicast probe usually follows the default LAN route more reliably than
    # the SSDP multicast route, which can resolve to loopback on some Windows PCs.
    for destination in (("8.8.8.8", 53), ("239.255.255.250", 1900)):
        probe = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            probe.connect(destination)
            candidates.append((300, probe.getsockname()[0]))
        except OSError:
            pass
        finally:
            probe.close()

    try:
        for info in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET,
                                       socket.SOCK_DGRAM):
            candidates.append((200, info[4][0]))
    except OSError:
        pass

    candidates.extend(_windows_ipconfig_candidates())

    try:
        import psutil

        stats = psutil.net_if_stats()
        virtual_words = ("virtual", "vmware", "vethernet", "loopback", "docker")
        for interface, addresses in psutil.net_if_addrs().items():
            interface_score = 100
            if stats.get(interface) and stats[interface].isup:
                interface_score += 20
            if any(word in interface.lower() for word in virtual_words):
                interface_score -= 50
            for address in addresses:
                if address.family == socket.AF_INET:
                    candidates.append((interface_score, address.address))
    except (ImportError, OSError):
        pass

    usable = []
    for score, candidate in candidates:
        try:
            address = ipaddress.ip_address(candidate)
        except ValueError:
            continue
        if (address.version == 4 and not address.is_loopback and
                not address.is_unspecified and not address.is_multicast):
            if any(address in network for network in RFC1918_NETWORKS):
                score += 500
            elif address.is_private:
                score += 10
            if not address.is_link_local:
                score += 5
            usable.append((score, candidate))
    if usable:
        return max(usable, key=lambda item: item[0])[1]
    raise RuntimeError("unable to find a non-loopback IPv4 address; pass --host")


def stable_uuid(host: str) -> str:
    seed = "%s|%s|%s" % (socket.gethostname(), uuid.getnode(), host)
    return str(uuid.uuid5(uuid.NAMESPACE_DNS, seed))


def validate_media_url(value: str) -> str:
    parsed = urlparse(value)
    if parsed.scheme.lower() not in ("http", "https") or not parsed.netloc:
        raise ValueError("only absolute HTTP and HTTPS media URLs are supported")
    return value


def parse_upnp_time(value: str) -> int:
    match = TIME_RE.match(value.strip())
    if not match:
        raise ValueError("invalid UPnP time value")
    milliseconds = (
        int(match.group("hours")) * 3600000
        + int(match.group("minutes")) * 60000
        + int(match.group("seconds")) * 1000
    )
    fraction = match.group("fraction") or ""
    if fraction:
        milliseconds += int((fraction + "000")[:3])
    return milliseconds


def format_upnp_time(milliseconds: int) -> str:
    milliseconds = max(0, int(milliseconds))
    seconds = milliseconds // 1000
    return "%02d:%02d:%02d" % (seconds // 3600, (seconds // 60) % 60, seconds % 60)
