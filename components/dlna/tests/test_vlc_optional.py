import pytest

from receiver import load_vlc


def test_libvlc_loads_when_available():
    try:
        vlc = load_vlc()
    except RuntimeError:
        pytest.skip("libVLC is not installed")
    assert vlc.libvlc_get_version()
