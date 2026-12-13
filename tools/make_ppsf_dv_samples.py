from pathlib import Path
import json
import struct
import zipfile

OUT = Path(__file__).resolve().parents[1] / "samples"
OUT.mkdir(exist_ok=True)


def i(value):
    return struct.pack("<i", value)


def s(value):
    data = value.encode("utf-8")
    return i(len(data)) + data


def block(data):
    return i(len(data)) + data


def ppsf_event(pos, length, pitch, lyric, extra=None):
    event = {
        "pos": pos,
        "length": length,
        "note_number": pitch,
        "lyric": lyric,
        "enabled": True,
    }
    if extra:
        event["CustomNote"] = extra
    return event


ppsf = {
    "ppsf": {
        "app_ver": "3.0.0.0",
        "ppsf_ver": "2.0",
        "project": {
            "name": "PPSF Demo",
            "sampling_rate": 44100,
            "tempo": {"const": 1200000, "sequence": [], "use_sequence": False},
            "meter": {"const": {"nume": 4, "denomi": 4}, "use_sequence": False},
            "dvl_track": [
                {
                    "name": "Lead",
                    "enabled": True,
                    "singer": {"name": "Miku"},
                    "events": [
                        ppsf_event(480, 480, 60, "ら", "keep-note"),
                        ppsf_event(960, 480, 62, "らら"),
                        ppsf_event(1440, 480, 64, "る"),
                    ],
                    "mixer": {"keep": True},
                },
                {
                    "name": "Harmony",
                    "enabled": True,
                    "singer": {"name": "Rin"},
                    "events": [ppsf_event(0, 480, 55, "は")],
                },
            ],
            "audio_track": {"keep": "audio"},
        },
        "gui_settings": {"keep": "gui"},
    },
    "CustomContainer": "keep-container",
}
with zipfile.ZipFile(OUT / "Piapro-Demo.ppsf", "w", zipfile.ZIP_DEFLATED) as archive:
    archive.writestr("ppsf.json", json.dumps(ppsf, ensure_ascii=False, indent=2) + "\n")
    archive.writestr("audio.wav", b"not really audio")
    archive.writestr("notes.txt", "keep this entry")
    archive.writestr("manifest.xml", '<?xml version="1.0"?><Manifest><Entry>ppsf.json</Entry></Manifest>')

plain_ppsf = {
    "ppsf": {
        "app_ver": "3.0.0.0",
        "ppsf_ver": "2.0",
        "project": {
            "tempo": {"const": 900000, "sequence": [], "use_sequence": False},
            "meter": {"const": {"nume": 3, "denomi": 4}, "use_sequence": False},
            "dvl_track": [
                {
                    "name": "Plain",
                    "events": [{"pos": 0, "length": 480, "note_number": 65, "lyric": "pa", "enabled": True}],
                }
            ],
        },
    }
}
(OUT / "Piapro-Plain.ppsf").write_text(
    json.dumps(plain_ppsf, ensure_ascii=False, indent=2) + "\n", encoding="utf-8-sig"
)

broken_ppsf = {
    "ppsf": {
        "app_ver": "3.0.0.0",
        "ppsf_ver": "2.0",
        "project": {
            "tempo": {"const": 1200000, "sequence": [], "use_sequence": False},
            "meter": {"const": {"nume": 4, "denomi": 4}, "use_sequence": False},
            "dvl_track": [
                {
                    "name": "Broken",
                    "events": [{"length": 480, "note_number": 60, "lyric": "bad"}],
                }
            ],
        },
    }
}
with zipfile.ZipFile(OUT / "Piapro-Broken.ppsf", "w", zipfile.ZIP_DEFLATED) as archive:
    archive.writestr("ppsf.json", json.dumps(broken_ppsf, ensure_ascii=False, indent=2) + "\n")


def dv_note(start, length, pitch, pinyin, hanzi):
    return (
        i(start)
        + i(length)
        + i(115 - pitch)
        + i(0)
        + s(pinyin)
        + s(hanzi)
        + b"\x00"
        + block(b"\x00" * 8)
        + block(b"\x01\x02\x03\x04KEEP-NOTE")
        + b"\x00" * 18
        + i(0)
        + i(0)
        + i(20)
        + i(0)
        + i(-1)
        + s("")
        + i(-1)
    )


def dv_segment(start, length, name, singer, notes):
    notes_block = i(len(notes)) + b"".join(notes)
    params = b"".join(block(i(0)) for _ in range(7))
    return (
        i(start)
        + i(length)
        + s(name)
        + s(singer)
        + block(notes_block)
        + params
    )


def dv_track(name, segments):
    # mute, solo, volume, balance (4 raw bytes), reserved 4 bytes
    common = b"\x00\x00" + i(30) + i(0) + i(0)
    return (
        i(0)
        + s(name)
        + common
        + i(len(segments))
        + b"".join(segments)
    )


def dv_header():
    return b"SHARPKEY" + i(5) + b"\x00" * 36


def dv_file(header, tempos, beats, tracks):
    data = i(len(tempos))
    for tick, bpm in tempos:
        data += i(tick) + i(bpm)
    data += i(0)
    data += i(len(beats))
    for measure, numerator, denominator in beats:
        data += i(measure) + i(numerator) + i(denominator)
    data += i(len(tracks))
    data += b"".join(tracks)
    result = bytearray(header + data)
    struct.pack_into("<i", result, 12, len(result) - 16)
    return bytes(result)


lead = dv_segment(
    0,
    1920,
    "Segment 1",
    "Miku",
    [
        dv_note(0, 480, 60, "ra", "ら"),
        dv_note(480, 480, 62, "ra", "ら"),
        dv_note(960, 480, 64, "ru", "る"),
    ],
)
harmony = dv_segment(0, 480, "Segment 1", "Rin", [dv_note(0, 480, 55, "ha", "は")])
demo = dv_file(
    dv_header(),
    [(0, 12000), (480, 9000)],
    [(-3, 4, 4)],
    [dv_track("Lead", [lead]), dv_track("Harmony", [harmony])],
)
(OUT / "DeepVocal-Demo.dv").write_bytes(demo)

broken = dv_file(dv_header(), [(0, 12000)], [(-3, 4, 4)], [])
(OUT / "DeepVocal-Broken.dv").write_bytes(broken)
