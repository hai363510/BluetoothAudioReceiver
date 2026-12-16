import pytest

from receiver import choose_host, format_upnp_time, parse_upnp_time, stable_uuid, validate_media_url


@pytest.mark.parametrize("value,expected", [
    ("00:00:00", 0), ("01:02:03", 3723000), ("00:00:01.25", 1250),
])
def test_parse_upnp_time(value, expected):
    assert parse_upnp_time(value) == expected


@pytest.mark.parametrize("value", ["1:2:3", "00:99:00", "abc", ""])
def test_parse_upnp_time_rejects_invalid(value):
    with pytest.raises(ValueError):
        parse_upnp_time(value)


def test_format_upnp_time():
    assert format_upnp_time(3723999) == "01:02:03"
    assert format_upnp_time(-1) == "00:00:00"


def test_validate_media_url():
    assert validate_media_url("https://example.test/movie.mp4") == "https://example.test/movie.mp4"
    for value in ("file:///etc/passwd", "rtsp://example.test/stream", "relative.mp4", ""):
        with pytest.raises(ValueError):
            validate_media_url(value)


def test_choose_explicit_host():
    assert choose_host("192.168.1.2") == "192.168.1.2"
    for value in ("0.0.0.0", "239.1.2.3", "::1", "not-an-ip"):
        with pytest.raises(ValueError):
            choose_host(value)


def test_choose_host_falls_back_when_multicast_route_is_loopback(monkeypatch):
    class FakeSocket:
        def connect(self, destination):
            self.destination = destination

        def getsockname(self):
            return ("198.18.0.1", 12345)

        def close(self):
            pass

    monkeypatch.setattr("receiver.util.socket.socket",
                        lambda *args, **kwargs: FakeSocket())
    monkeypatch.setattr("receiver.util.socket.getaddrinfo",
                        lambda *args, **kwargs: [
                            (2, 2, 17, "", ("192.168.50.20", 0)),
                        ])
    monkeypatch.setattr("receiver.util._windows_ipconfig_candidates",
                        lambda: [])

    assert choose_host() == "192.168.50.20"


def test_stable_uuid_is_stable():
    assert stable_uuid("192.168.1.2") == stable_uuid("192.168.1.2")
    assert stable_uuid("192.168.1.2") != stable_uuid("192.168.1.3")
