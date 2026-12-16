import asyncio

import pytest

from receiver import ROOT_DEVICE, SsdpServer, parse_ssdp


class FakeTransport:
    def __init__(self):
        self.sent = []

    def sendto(self, data, addr):
        self.sent.append((data, addr))


def test_parse_ssdp():
    first, headers = parse_ssdp(b'M-SEARCH * HTTP/1.1\r\nMAN: "ssdp:discover"\r\nST: upnp:rootdevice\r\n\r\n')
    assert first == "M-SEARCH * HTTP/1.1"
    assert headers["ST"] == ROOT_DEVICE


@pytest.mark.asyncio
async def test_search_response():
    server = SsdpServer("192.168.1.2", "http://192.168.1.2:8000/device.xml", "abcd")
    server.transport = FakeTransport()
    request = b'M-SEARCH * HTTP/1.1\r\nMAN: "ssdp:discover"\r\nMX: 0\r\nST: upnp:rootdevice\r\n\r\n'
    server.datagram_received(request, ("192.168.1.10", 12345))
    await asyncio.sleep(0.01)
    assert len(server.transport.sent) == 1
    data, address = server.transport.sent[0]
    assert address == ("192.168.1.10", 12345)
    assert b"HTTP/1.1 200 OK" in data
    assert b"ST: upnp:rootdevice" in data


def test_alive_and_byebye_headers():
    server = SsdpServer("192.168.1.2", "http://192.168.1.2:8000/device.xml", "abcd")
    server.transport = FakeTransport()
    server.send_notify("ssdp:alive")
    assert len(server.transport.sent) == 6
    assert all(b"LOCATION:" in packet for packet, _ in server.transport.sent)
    server.transport.sent.clear()
    server.send_notify("ssdp:byebye")
    assert all(b"LOCATION:" not in packet for packet, _ in server.transport.sent)
