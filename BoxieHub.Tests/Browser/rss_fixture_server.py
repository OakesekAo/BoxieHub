"""Private deterministic RSS/media origin for real importer browser acceptance.
Run beside the test app, bound to loopback. Never added to application routes.
"""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import os

port = int(os.environ.get('BOXIE_RSS_FIXTURE_PORT', '8788'))
audio = (Path(__file__).parent / 'fixtures' / 'chime.mp3').read_bytes()
feed = f'''<?xml version="1.0" encoding="UTF-8"?>
<rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd"><channel>
<title>BoxieHub acceptance podcast</title><description>Generated test audio only.</description>
<item><guid>boxie-fixture-chime-1</guid><title>RSS acceptance chime</title><description>A quiet one-second test tone.</description>
<enclosure url="http://127.0.0.1:{port}/episode.mp3" type="audio/mpeg" length="{len(audio)}" />
<itunes:duration>1</itunes:duration><pubDate>Sun, 20 Dec 2026 12:00:00 GMT</pubDate></item>
</channel></rss>'''.encode()

class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path not in ['/feed.xml', '/episode.mp3']:
            self.send_error(404); return
        # Mirrors the production CDN failure: anonymous requests are refused.
        if not self.headers.get('User-Agent'):
            self.send_error(403); return
        data, mime = (feed, 'application/rss+xml') if self.path == '/feed.xml' else (audio, 'audio/mpeg')
        self.send_response(200)
        self.send_header('Content-Type', mime)
        self.send_header('Content-Length', str(len(data)))
        self.end_headers(); self.wfile.write(data)
    def log_message(self, *_):
        pass

print('RSS_FIXTURE_READY', flush=True)
ThreadingHTTPServer(('127.0.0.1', port), Handler).serve_forever()
