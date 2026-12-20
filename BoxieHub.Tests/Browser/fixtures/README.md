# Audio fixture

`chime.mp3` is a generated one-second 440 Hz sine wave, attenuated to 3% volume.
It contains no recording or third-party audio. It supports real MP3 decoding,
file-upload and RSS background-import tests without a network download.

Regenerate with FFmpeg:

```sh
ffmpeg -f lavfi -i 'sine=frequency=440:duration=1:sample_rate=16000' -af volume=0.03 -codec:a libmp3lame -b:a 32k -y chime.mp3
```

`rss_fixture_server.py` listens on loopback only and supplies the fixture to the
separate application process. CI starts it before browser acceptance. External
YouTube acceptance remains opt-in; deterministic unit tests never contact YouTube.
