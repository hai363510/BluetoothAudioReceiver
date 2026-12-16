import logging
from logging.handlers import RotatingFileHandler
from receiver.diagnostics import DiagnosticFormatter, redact_log


def test_vlc_signed_urls_and_auth_are_redacted():
    text = redact_log('GET /video?ups_key=secret&ups_userid=123 HTTP/1.1\n'
                      'opening http://user:password@host:4455/video?token=secret\n'
                      'Authorization: Basic hidden\n--http-password=controlsecret')
    for secret in ('secret', 'password@', 'ups_userid', 'hidden', 'controlsecret'):
        assert secret not in text
    assert 'host:4455/video' in text


def test_rotating_log_keeps_latest_error_and_redacts(tmp_path):
    path = tmp_path / 'vlc.log'
    handler = RotatingFileHandler(str(path), maxBytes=150, backupCount=2, encoding='utf-8')
    handler.setFormatter(DiagnosticFormatter('%(message)s'))
    try:
        for index in range(20):
            handler.handle(logging.LogRecord('vlc', logging.INFO, '', 0,
                           'frame %s http://user:password@host/video?token=secret', (index,), None))
        handler.handle(logging.LogRecord('vlc', logging.ERROR, '', 0, 'decoder failed', (), None))
    finally:
        handler.close()
    assert 'decoder failed' in path.read_text(encoding='utf-8')
    files = list(tmp_path.glob('vlc.log*'))
    assert len(files) <= 3
    assert all('secret' not in p.read_text(encoding='utf-8') for p in files)
