"""Generates the sample Synthesizer V projects used by the tests and the app."""

import json
import zipfile
from pathlib import Path

Q = 705_600_000  # blicks per quarter note
BAR = Q * 4

OUT = Path(__file__).resolve().parent.parent / "samples"
OUT.mkdir(exist_ok=True)


def note(onset, duration, pitch, lyric, glide=0.04):
    return {
        "onset": onset,
        "duration": duration,
        "pitch": pitch,
        "lyrics": lyric,
        "phonemes": "",
        "musicalType": "singing",
        "attributes": {"tF0Left": glide, "tF0Right": glide},
    }


def ballad():
    notes = [
        note(0, Q, 60, "mer"),
        note(Q, Q, 62, "ha"),
        note(2 * Q, Q, 64, "ba"),
        note(3 * Q, Q, 67, "lar"),
        note(BAR, Q, 69, "gö"),
        note(BAR + Q, Q, 67, "nül"),
        note(BAR + 2 * Q, Q, 64, "den"),
        note(BAR + 3 * Q, 2 * Q, 62, "de"),
    ]
    project = {
        "version": 110,
        "time": {
            "meter": [{"index": 0, "numerator": 4, "denominator": 4}],
            "tempo": [
                {"position": 0, "beatPerMinute": 96},
                {"position": 3 * BAR, "beatPerMinute": 104},
            ],
        },
        "library": [],
        "tracks": [
            {
                "name": "Lead Vocal",
                "dispColor": "#FF6B6B",
                "dispOrder": 0,
                "renderEnabled": True,
                "mixer": {"gain": -3, "pan": 0, "mute": False, "solo": False},
                "unknownTrackField": [1, 2, 3],
                "mainRef": {
                    "groupID": "ballad-1",
                    "blickOffset": 0,
                    "pitchOffset": 0,
                    "database": {"name": "Example Voice", "language": "japanese"},
                },
                "mainGroup": {
                    "name": "Verse",
                    "uuid": "ballad-1",
                    "notes": notes,
                    "parameters": {
                        "pitchDelta": {
                            "mode": "linear",
                            "points": [0, 0, 2 * Q, -50, 3 * Q, 0, BAR, 80, BAR + 3 * Q, 0],
                        },
                        "loudness": {"mode": "linear", "points": [0, 0, BAR, 2]},
                    },
                },
                "parameters": {
                    "pitchDelta": {"mode": "linear", "points": [0, 0, 2 * BAR, -20]}
                },
            }
        ],
        "renderConfig": {"destination": "C:/out", "fileName": "ballad.wav"},
        "customVendorTag": {"keep": True, "why": "test preservation"},
    }
    (OUT / "Studio1-Ballad.svp").write_text(
        json.dumps(project, ensure_ascii=False, indent=2), encoding="utf-8"
    )

    plain = dict(project)
    plain["customVendorTag"] = {"keep": True, "why": "plain json copy"}
    (OUT / "Plain-Project.json").write_text(
        json.dumps(plain, ensure_ascii=False, indent=2), encoding="utf-8"
    )


def chorus():
    verse = {
        "name": "Verse",
        "uuid": "g-verse",
        "notes": [
            note(0, Q, 57, "bir"),
            note(Q, Q, 59, "yaz"),
            note(2 * Q, Q, 60, "ge"),
            note(3 * Q, Q, 62, "ce"),
        ],
        "parameters": {"pitchDelta": {"mode": "linear", "points": [0, 0, Q, 60, 4 * Q, 0]}},
    }
    chorus_group = {
        "name": "Chorus",
        "uuid": "g-chorus",
        "notes": [
            note(0, Q, 64, "sen"),
            note(Q, Q, 65, "siz"),
            note(2 * Q, 2 * Q, 67, "ol"),
            note(4 * Q, Q, 64, "ma"),
        ],
        "parameters": {"pitchDelta": {"mode": "linear", "points": [0, 0, 2 * Q, -70, 4 * Q, 0]}},
        "pitchControls": [
            {"pos": 0, "pitch": 63.6},
            {"pos": Q, "pitch": 64.4},
            {"pos": 2 * Q, "pitch": 65.2},
            {"pos": 4 * Q, "pitch": 64.0},
        ],
    }

    project = {
        "version": 201,
        "timeAxis": {
            "tempo": [
                {"position": 0, "beatPerMinute": 120},
                {"position": 2 * BAR, "beatPerMinute": 132},
            ],
            "measure": [
                {"index": 0, "numerator": 4, "denominator": 4},
                {"index": 4, "numerator": 3, "denominator": 4},
            ],
        },
        "library": [verse, chorus_group],
        "tracks": [
            {
                "name": "Lead",
                "dispColor": "#4CC2FF",
                "dispOrder": 0,
                "renderEnabled": True,
                "mainRef": {"groupID": "g-verse", "blickOffset": 0, "pitchOffset": 0},
                "groups": [
                    {"groupID": "g-verse", "blickOffset": 0, "pitchOffset": 0},
                    {"groupID": "g-chorus", "blickOffset": BAR, "pitchOffset": 0},
                ],
                "mixer": {"gain": 0, "pan": 0, "mute": False, "solo": False},
            },
            {
                "name": "Harmony",
                "dispColor": "#B180FF",
                "dispOrder": 1,
                "renderEnabled": True,
                "mainRef": {"groupID": "g-chorus", "blickOffset": 0, "pitchOffset": 0},
                "groups": [
                    {"groupID": "g-chorus", "blickOffset": BAR, "pitchOffset": -12},
                ],
                "mixer": {"gain": -4, "pan": -20, "mute": False, "solo": False},
            },
            {
                "name": "Instrumental",
                "dispColor": "#9AA0A6",
                "dispOrder": 2,
                "renderEnabled": False,
                "groups": [
                    {
                        "groupID": None,
                        "blickOffset": 0,
                        "pitchOffset": 0,
                        "isInstrumental": True,
                        "audio": {"filename": "backing.wav", "duration": 12.5},
                    }
                ],
                "mixer": {"gain": 0, "pan": 0, "mute": False, "solo": False},
            },
        ],
        "renderConfig": {"destination": "", "fileName": "chorus.wav", "format": "wav"},
        "settings": {"editor": {"theme": "dark"}},
        "unknownProjectField": "please keep me",
    }

    # An older auto-save chunk, then the current one, separated by NUL.
    old = json.loads(json.dumps(project))
    old["version"] = 120
    old["library"][0]["notes"] = old["library"][0]["notes"][:2]
    old["unknownProjectField"] = "old chunk"

    text = json.dumps(old, ensure_ascii=False, indent=2) + "\0" + json.dumps(
        project, ensure_ascii=False, indent=2
    ) + "\0"
    (OUT / "Studio2-Chorus.svp").write_text(text, encoding="utf-8")

    # Same project, wrapped in a ZIP container with an extra file.
    payload = json.dumps(project, ensure_ascii=False, indent=2)
    with zipfile.ZipFile(OUT / "Studio2-Zipped.svp", "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("project.json", payload)
        archive.writestr("notes/readme.txt", "extra data that must survive a save")
        archive.writestr("thumbnail.json", '{"note": "not the project"}')
    return project


def utf16(project):
    variant = json.loads(json.dumps(project))
    variant["customVendorTag"] = {"keep": True, "why": "utf16"}
    (OUT / "Utf16-Demo.svp").write_bytes(
        b"\xff\xfe" + json.dumps(variant, ensure_ascii=False, indent=1).encode("utf-16-le")
    )


def vocaloid3():
    notes = []
    data = [
        (0, 480, 60, "mer"),
        (480, 480, 62, "ha"),
        (960, 480, 64, "ba"),
        (1440, 480, 67, "lar"),
        (1920, 480, 69, "gö"),
        (2400, 480, 67, "nül"),
        (2880, 480, 64, "den"),
        (3360, 960, 62, "de"),
    ]
    for i, (pos, dur, pitch, lyric) in enumerate(data):
        style = (
            '\n          <noteStyle><attr id="accent">50</attr></noteStyle>'
            if i == 0
            else ""
        )
        notes.append(
            f"""      <note>
        <posTick>{pos}</posTick>
        <durTick>{dur}</durTick>
        <noteNum>{pitch}</noteNum>
        <velocity>64</velocity>
        <lyric>{lyric}</lyric>
        <phnms></phnms>{style}
      </note>"""
        )

    xml = """<?xml version="1.0" encoding="UTF-8" standalone="no"?>
<vsq3 xmlns="http://www.yamaha.co.jp/vocaloid/schema/vsq3/" xmlns:v="http://www.yamaha.co.jp/voicebank/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:schemaLocation="http://www.yamaha.co.jp/vocaloid/schema/vsq3/ vsq3.xsd">
  <vender>Yamaha corporation</vender>
  <version>3.0.0.11</version>
  <vVoiceTable>
    <vVoice>
      <vBS>0</vBS><vPC>0</vPC><compID>0</compID><vVoiceName>Example Voice</vVoiceName>
      <vVoiceParam><breathiness>0</breathiness><brightness>0</brightness><clearness>0</clearness><opening>127</opening><genderFactor>64</genderFactor></vVoiceParam>
    </vVoice>
  </vVoiceTable>
  <mixer><masterUnit/><vsUnit><vsTNo>0</vsTNo></vsUnit></mixer>
  <masterTrack>
    <seqName>Vokal Edit Vocaloid Demo</seqName>
    <comment>Created for the VOCALOID parser test</comment>
    <resolution>480</resolution>
    <preMeasure>1</preMeasure>
    <timeSig><posMes>0</posMes><nume>4</nume><denomi>4</denomi></timeSig>
    <tempo><posTick>0</posTick><bpm>9600</bpm></tempo>
    <tempo><posTick>3840</posTick><bpm>10400</bpm></tempo>
  </masterTrack>
  <vsTrack>
    <vsTrackNo>0</vsTrackNo>
    <trackName>Lead Vocal</trackName>
    <comment></comment>
    <musicalPart>
      <posTick>0</posTick>
      <playTime>4320</playTime>
      <partName>Verse</partName>
      <comment></comment>
NOTES_PLACEHOLDER
      <singer><vBS>0</vBS><vPC>0</vPC><vID>0</vID></singer>
      <mCtrl><posTick>0</posTick><attr id="PBS">2</attr></mCtrl>
      <mCtrl><posTick>0</posTick><attr id="PIT">0</attr></mCtrl>
      <mCtrl><posTick>480</posTick><attr id="PIT">1024</attr></mCtrl>
      <mCtrl><posTick>960</posTick><attr id="PIT">0</attr></mCtrl>
    </musicalPart>
  </vsTrack>
  <seTrack/>
  <karaokeTrack/>
  <aux><auxID>custom</auxID><content>VOCALOID unknown data must survive</content></aux>
</vsq3>
"""
    xml = xml.replace("NOTES_PLACEHOLDER", "\n".join(notes))
    with zipfile.ZipFile(OUT / "Vocaloid3-Ballad.vsqx", "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("Project", xml)
        archive.writestr("thumbnail.png", b"not really a png")


def vocaloid4():
    def note(pos, dur, pitch, lyric):
        return f"""        <note>
          <t>{pos}</t>
          <dur>{dur}</dur>
          <n>{pitch}</n>
          <v>64</v>
          <y>{lyric}</y>
          <p></p>
        </note>"""

    lead = "\n".join(
        note(pos, 480, pitch, lyric)
        for pos, pitch, lyric in [
            (0, 64, "sen"),
            (480, 65, "siz"),
            (960, 67, "ol"),
            (1440, 64, "ma"),
            (1920, 62, "dan"),
        ]
    )
    harmony = "\n".join(
        note(pos, 960, pitch, lyric)
        for pos, pitch, lyric in [(0, 52, "sen"), (960, 53, "siz"), (1920, 55, "ol")]
    )

    xml = f"""<?xml version="1.0" encoding="UTF-8" standalone="no"?>
<vsq4 xmlns="http://www.yamaha.co.jp/vocaloid/schema/vsq4/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:schemaLocation="http://www.yamaha.co.jp/vocaloid/schema/vsq4/ vsq4.xsd">
  <vender>Yamaha corporation</vender>
  <version>4.0.0.3</version>
  <vVoiceTable>
    <vVoice><vBS>0</vBS><vPC>0</vPC><compID>0</compID><vVoiceName>Example Voice</vVoiceName></vVoice>
  </vVoiceTable>
  <mixer><masterUnit/><vsUnit><vsTNo>0</vsTNo></vsUnit></mixer>
  <masterTrack>
    <seqName>Vokal Edit Chorus Demo</seqName>
    <comment>Created for the VOCALOID 4 parser test</comment>
    <resolution>480</resolution>
    <preMeasure>0</preMeasure>
    <timeSig><m>0</m><nu>4</nu><de>4</de></timeSig>
    <tempo><t>0</t><v>12000</v></tempo>
    <tempo><t>3840</t><v>13200</v></tempo>
  </masterTrack>
  <vsTrack>
    <tNo>0</tNo>
    <name>Lead</name>
    <comment></comment>
    <vsPart>
      <t>1920</t>
      <playTime>3840</playTime>
      <name>Chorus</name>
      <comment></comment>
{lead}
      <cc><t>0</t><v id="PBS">2</v></cc>
      <cc><t>0</t><v id="P">0</v></cc>
      <cc><t>480</t><v id="P">2048</v></cc>
    </vsPart>
  </vsTrack>
  <vsTrack>
    <tNo>1</tNo>
    <name>Harmony</name>
    <comment></comment>
    <vsPart>
      <t>1920</t>
      <playTime>3840</playTime>
      <name>Chorus low</name>
      <comment></comment>
{harmony}
    </vsPart>
  </vsTrack>
  <aux><auxID>custom</auxID><content>keep this node</content></aux>
</vsq4>
"""
    with zipfile.ZipFile(OUT / "Vocaloid4-Chorus.vsqx", "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("Project", xml)
        archive.writestr("readme.txt", "extra entry that must survive")


def vocaloid2():
    notes = []
    for pos, dur, pitch, lyric in [
        (0, 480, 60, "vo"),
        (480, 480, 62, "kal"),
        (960, 480, 64, "e"),
        (1440, 480, 67, "dit"),
    ]:
        notes.append(
            f"""      <note>
        <posTick>{pos}</posTick>
        <durTick>{dur}</durTick>
        <noteNum>{pitch}</noteNum>
        <velocity>64</velocity>
        <lyric>{lyric}</lyric>
        <phn></phn>
      </note>"""
        )

    xml = """<?xml version="1.0" encoding="UTF-8" standalone="no"?>
<vsq xmlns="http://www.yamaha.co.jp/vocaloid/schema/vsq/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:schemaLocation="http://www.yamaha.co.jp/vocaloid/schema/vsq/ vsq.xsd">
  <vender>Yamaha corporation</vender>
  <version>2.0.0.1</version>
  <VSQVersion>VSQ3</VSQVersion>
  <masterTrack>
    <seqName>Vokal Edit VSQ Demo</seqName>
    <comment>Older XML shape</comment>
    <resolution>480</resolution>
    <preMeasure>0</preMeasure>
    <timeSig><posMes>0</posMes><nume>4</nume><denomi>4</denomi></timeSig>
    <tempo><posTick>0</posTick><bpm>12000</bpm></tempo>
  </masterTrack>
  <vsTrack>
    <vsTrackNo>0</vsTrackNo>
    <trackName>Lead</trackName>
    <comment></comment>
    <musicalPart>
      <posTick>0</posTick>
      <playTime>1920</playTime>
      <partName>Demo</partName>
      <comment></comment>
NOTES_PLACEHOLDER
      <pitchBendSens>2</pitchBendSens>
      <pitchBend>
        <BP><pos>0</pos><val>0</val></BP>
        <BP><pos>240</pos><val>4096</val></BP>
        <BP><pos>480</pos><val>0</val></BP>
      </pitchBend>
    </musicalPart>
  </vsTrack>
  <aux><auxID>custom</auxID><content>old shape data</content></aux>
</vsq>
"""
    xml = xml.replace("NOTES_PLACEHOLDER", "\n".join(notes))
    (OUT / "Vocaloid2-Demo.vsq").write_text(xml, encoding="utf-8")


def utau():
    shift_jis_lines = [
        "[#VERSION]",
        "Version=0.4.0.0",
        "[#SETTING]",
        "Tempo=120.00",
        "Tracks=1",
        "ProjectName=Vokal Edit UST Demo",
        "[#CUSTOM]",
        "Comment=この行は保存される",
        "[#TRACK0000]",
    ]
    blocks = [
        (480, "ら", 60, "25.5", "CustomField=keep-this"),
        (480, "らら", 62, "20.0", "CustomField=second"),
        (480, "る", 64, "15.0", "CustomField=third"),
        (240, "R", 60, "0", "CustomField=rest"),
        (480, "れ", 67, "10.0", "CustomField=after-rest"),
    ]
    for index, (length, lyric, pitch, preutterance, custom) in enumerate(blocks):
        shift_jis_lines.extend(
            [
                f"[#{index:04d}]",
                f"Length={length}",
                f"Lyric={lyric}",
                f"NoteNum={pitch}",
                f"PreUtterance={preutterance}",
                "Velocity=100",
                "Intensity=100",
                "Modulation=0",
                "Flags=",
                "PBS=",
                "PBW=",
                "PBY=",
                "VBR=",
                "Envelope=",
                custom,
                "",
            ]
        )
    shift_jis_lines.append("[#TRACK0000END]")
    shift_jis_text = "\r\n".join(shift_jis_lines) + "\r\n"
    (OUT / "Utau-ShiftJis.ust").write_bytes(shift_jis_text.encode("cp932"))

    utf8_lines = [
        "[#VERSION]",
        "Version=0.4.0.0",
        "[#SETTING]",
        "Tempo=96.00",
        "Tracks=1",
        "[#TRACK0000]",
    ]
    for index, (length, lyric, pitch) in enumerate(
        [(480, "çiçek", 60), (480, "güneş", 62), (960, "ışık", 65)]
    ):
        utf8_lines.extend(
            [
                f"[#{index:04d}]",
                f"Length={length}",
                f"Lyric={lyric}",
                f"NoteNum={pitch}",
                "PreUtterance=18.0",
                "Velocity=100",
                "Intensity=100",
                "Modulation=0",
                "Flags=",
                "PBS=",
                "PBW=",
                "PBY=",
                "VBR=",
                "Envelope=",
                "UnknownUtf8Field=korunur",
                "",
            ]
        )
    utf8_lines.append("[#TRACK0000END]")
    (OUT / "Utau-Utf8.ust").write_text("\n".join(utf8_lines) + "\n", encoding="utf-8")

    ustx = """name: USTX Demo
comment: ""
output_dir: Vocal
cache_dir: UCache
ustx_version: "0.6"
resolution: 480
bpm: 120
beat_per_bar: 4
beat_unit: 4
time_signatures:
- bar_position: 0
  beat_per_bar: 4
  beat_unit: 4
tempos:
- position: 0
  bpm: 120
tracks:
- track_name: Lead
  singer: Example Voice
  phonemizer: OpenUtau.Core.DefaultPhonemizer
  renderer_settings: {}
  mute: false
  solo: false
  volume: 0
- track_name: Harmony
  singer: Example Voice
  phonemizer: OpenUtau.Core.DefaultPhonemizer
  renderer_settings: {}
  mute: false
  solo: false
  volume: -3
voice_parts:
- name: Lead Part
  comment: ""
  track_no: 0
  position: 0
  notes:
  - position: 0
    duration: 480
    tone: 60
    lyric: ら
    pitch:
      data:
      - {x: -40, y: 0, shape: io}
      - {x: 40, y: 0, shape: io}
      snap_first: true
    vibrato: {length: 0, period: 175, depth: 25, in: 10, out: 10, shift: 0, drift: 0, vol_link: 0}
    x_note_tag: keep-note
  - position: 480
    duration: 480
    tone: 62
    lyric: らら
    pitch:
      data:
      - {x: -40, y: 0, shape: io}
      - {x: 40, y: 0, shape: io}
      snap_first: true
  curves: []
- name: Harmony Part
  comment: ""
  track_no: 1
  position: 960
  notes:
  - position: 0
    duration: 960
    tone: 55
    lyric: る
    pitch:
      data:
      - {x: -40, y: 0, shape: io}
      - {x: 40, y: 0, shape: io}
      snap_first: true
  curves: []
x_project_tag: keep-project
"""
    (OUT / "OpenUtau-Demo.ustx").write_bytes(b"\xef\xbb\xbf" + ustx.encode("utf-8"))


def vlq(value):
    buffer = value & 0x0FFFFFFF
    out = bytearray([buffer & 0x7F])
    buffer >>= 7
    while buffer:
        out.insert(0, (buffer & 0x7F) | 0x80)
        buffer >>= 7
    return bytes(out)


def midi_meta(tick, meta_type, data):
    return (tick, 0xFF, bytes([meta_type]) + vlq(len(data)) + data)


def midi_channel(tick, status, data):
    return (tick, status, bytes(data))


def midi_note(tick, pitch, duration, channel=0, velocity=80, off_velocity=0, use_note_on_off=False):
    off_status = 0x80 | channel if use_note_on_off else 0x90 | channel
    off_data = [pitch, off_velocity if use_note_on_off else 0]
    return [
        midi_channel(tick, 0x90 | channel, [pitch, velocity]),
        midi_channel(tick + duration, off_status, off_data),
    ]


def midi_text(tick, text, encoding="utf-8", meta_type=0x01):
    return midi_meta(tick, meta_type, text.encode(encoding))


def midi_lyric(tick, text, encoding="utf-8"):
    return midi_text(tick, text, encoding, 0x05)


def midi_track_name(tick, text, encoding="utf-8"):
    return midi_meta(tick, 0x03, text.encode(encoding))


def midi_track(events, running_status=False):
    events = sorted(events, key=lambda item: item[0])
    body = bytearray()
    previous_tick = 0
    previous_status = None
    for tick, status, payload in events:
        body += vlq(tick - previous_tick)
        previous_tick = tick
        if status < 0xF0:
            if running_status and previous_status == status:
                body += payload
            else:
                body.append(status)
                body += payload
            previous_status = status
        else:
            body.append(status)
            body += payload
            previous_status = None
    body += b"\x00\xff\x2f\x00"
    return b"MTrk" + len(body).to_bytes(4, "big") + body


def midi_header(fmt, track_count, division):
    return (
        b"MThd"
        + (6).to_bytes(4, "big")
        + fmt.to_bytes(2, "big")
        + track_count.to_bytes(2, "big")
        + division.to_bytes(2, "big")
    )


def midi():
    master = [
        midi_track_name(0, "Master Track"),
        midi_meta(0, 0x58, bytes([4, 2, 24, 8])),
        midi_meta(0, 0x02, b"(c) VokalEdit sample"),
        midi_meta(0, 0x51, (500000).to_bytes(3, "big")),
        midi_meta(0, 0x06, b"Section A"),
        midi_meta(960, 0x51, (600000).to_bytes(3, "big")),
    ]

    vocal = [midi_track_name(0, "Lead Vocal")]
    vocal.append((0, 0xF0, vlq(3) + bytes([0x7D, 0x01, 0x02])))
    vocal.append(midi_channel(0, 0xB0, [64, 127]))
    vocal.append(midi_channel(240, 0xE0, [0, 64]))
    vocal.append(midi_meta(0, 0x7F, b"vendor-meta"))
    for index, (tick, pitch, lyric) in enumerate(
        [(0, 60, "mer"), (480, 62, "ha"), (960, 64, "ba"), (1440, 67, "lar")]
    ):
        vocal.append(midi_lyric(tick, lyric, "shift_jis"))
        vocal.extend(midi_note(tick, pitch, 480, 0, 80, use_note_on_off=False))

    unknown = b"Xtra" + (4).to_bytes(4, "big") + b"keep"
    data = (
        midi_header(1, 2, 480)
        + midi_track(master)
        + unknown
        + midi_track(vocal, running_status=True)
    )
    (OUT / "Midi-Ballad.mid").write_bytes(data)

    format0 = [
        midi_track_name(0, "Format 0 Demo"),
        midi_meta(0, 0x58, bytes([3, 2, 24, 8])),
        midi_meta(0, 0x51, (666667).to_bytes(3, "big")),
        midi_lyric(0, "one"),
        midi_lyric(96, "two"),
        midi_lyric(192, "three"),
    ]
    format0.extend(midi_note(0, 60, 96, 0, 90, use_note_on_off=True))
    format0.extend(midi_note(96, 64, 96, 0, 90, use_note_on_off=False))
    format0.extend(midi_note(192, 67, 192, 0, 90, use_note_on_off=False))
    format0.append(midi_meta(288, 0x06, b"End marker"))
    (OUT / "Midi-Format0.mid").write_bytes(
        midi_header(0, 1, 96) + midi_track(format0, running_status=True)
    )

    smpte_master = [
        midi_track_name(0, "Master Track"),
        midi_meta(0, 0x58, bytes([4, 2, 24, 8])),
        midi_meta(0, 0x51, (500000).to_bytes(3, "big")),
    ]
    smpte_vocal = [midi_track_name(0, "SMPTE Vocal")]
    for index, (tick, pitch, lyric) in enumerate(
        [(0, 60, "smpte"), (1000, 62, "time"), (2000, 64, "code")]
    ):
        smpte_vocal.append(midi_lyric(tick, lyric))
        smpte_vocal.extend(midi_note(tick, pitch, 500))
    division = ((0x100 - 25) << 8) | 40
    (OUT / "Midi-Smpte.mid").write_bytes(
        midi_header(1, 2, division)
        + midi_track(smpte_master)
        + midi_track(smpte_vocal)
    )

    def vsq_text_events(text):
        payload = text.encode("cp932")
        events = []
        offset = 0
        index = 0
        while offset < len(payload) or index == 0:
            prefix = f"DM:{index:0000}:".encode("ascii")
            count = min(127 - len(prefix), len(payload) - offset)
            events.append(midi_meta(0, 0x01, prefix + payload[offset:offset + count]))
            offset += count
            index += 1
            if count == 0:
                break
        return events

    ini = """[Common]
Version=DSB301
Name=Voice1
Color=181,162,123
DynamicsMode=1
PlayMode=1
[Master]
PreMeasure=4
[Mixer]
MasterFeder=-10
MasterPanpot=0
MasterMute=0
OutputMode=0
Tracks=1
Feder0=0
Panpot0=0
Mute0=0
Solo0=0
[EventList]
0=ID#0000
1920=ID#0001
2400=ID#0002
2880=ID#0003
3840=EOS
[ID#0000]
Type=Singer
IconHandle=h#0000
[ID#0001]
Type=Anote
Length=480
Note#=60
Dynamics=64
PMBendDepth=8
PMBendLength=0
PMbPortamentoUse=0
DEMdecGainRate=22
DEMaccent=100
LyricHandle=h#0001
[ID#0002]
Type=Anote
Length=480
Note#=62
Dynamics=64
PMBendDepth=8
PMBendLength=0
PMbPortamentoUse=0
DEMdecGainRate=22
DEMaccent=100
LyricHandle=h#0002
[ID#0003]
Type=Anote
Length=960
Note#=64
Dynamics=64
PMBendDepth=8
PMBendLength=0
PMbPortamentoUse=0
DEMdecGainRate=22
DEMaccent=100
LyricHandle=h#0003
[h#0000]
IconID=$07010000
IDS=Miku
Original=0
Caption=
Length=1
Language=0
Program=0
[h#0001]
L0="ら","4 a",0.000000,64,0,0
[h#0002]
L0="らら","4 a",0.000000,64,0,0
[h#0003]
L0="る","4 a",0.000000,64,0,0
"""
    vsq_master = [
        midi_track_name(0, "Master Track"),
        midi_meta(0, 0x58, bytes([4, 2, 24, 8])),
        midi_meta(0, 0x51, (500000).to_bytes(3, "big")),
        midi_meta(1920, 0x51, (600000).to_bytes(3, "big")),
    ]
    vsq_normal = [midi_track_name(0, "Voice1")]
    vsq_normal.extend(vsq_text_events(ini))
    vsq_normal.append(midi_channel(0, 0xB0, [99, 1]))
    vsq_normal.append(midi_channel(0, 0xB0, [98, 0]))
    vsq_normal.append(midi_channel(0, 0xB0, [6, 64]))
    vsq_normal.append(midi_channel(0, 0xB0, [38, 0]))
    (OUT / "Vocaloid2-Binary.vsq").write_bytes(
        midi_header(1, 2, 480)
        + midi_track(vsq_master)
        + midi_track(vsq_normal)
    )

    chunk_master = [
        midi_track_name(0, "Master Track"),
        midi_meta(0, 0x58, bytes([4, 2, 24, 8])),
        midi_meta(0, 0x51, (500000).to_bytes(3, "big")),
    ]
    chunk_vocal = [midi_track_name(0, "Vsq Chunk Vocal")]
    chunk_vocal.append(midi_lyric(0, "chunk"))
    chunk_vocal.extend(midi_note(0, 60, 480))
    vsq_chunk = b"VSQ " + (10).to_bytes(4, "big") + b"keep-chunk"
    (OUT / "Midi-VsqChunk.mid").write_bytes(
        midi_header(1, 2, 480)
        + midi_track(chunk_master)
        + vsq_chunk
        + midi_track(chunk_vocal)
    )


def musicxml():
    partwise = """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE score-partwise PUBLIC "-//Recordare//DTD MusicXML 4.0 Partwise//EN" "http://www.musicxml.org/dtds/partwise.dtd">
<score-partwise version="4.0">
  <work><work-title>VokalEdit MusicXML Demo</work-title></work>
  <identification><creator type="composer">VokalEdit</creator></identification>
  <part-list>
    <score-part id="P1"><part-name>Lead Vocal</part-name></score-part>
  </part-list>
  <part id="P1">
    <measure number="1">
      <print new-system="yes"/>
      <attributes>
        <divisions>96</divisions>
        <key><fifths>1</fifths></key>
        <time><beats>4</beats><beat-type>4</beat-type></time>
        <clef><sign>G</sign><line>2</line></clef>
      </attributes>
      <direction><direction-type><words>keep this direction</words></direction-type></direction>
      <sound tempo="96"/>
      <note>
        <pitch><step>C</step><octave>4</octave></pitch>
        <duration>96</duration><type>quarter</type>
        <tie type="start"/>
        <lyric number="1"><syllabic>begin</syllabic><text>mer</text></lyric>
      </note>
      <note>
        <pitch><step>D</step><octave>4</octave></pitch>
        <duration>96</duration><type>quarter</type>
        <tie type="stop"/><tie type="start"/>
        <lyric number="1"><syllabic>middle</syllabic><text>ha</text></lyric>
      </note>
      <note>
        <chord/>
        <pitch><step>E</step><octave>5</octave></pitch>
        <duration>96</duration><type>quarter</type>
      </note>
      <note>
        <pitch><step>E</step><octave>4</octave></pitch>
        <duration>96</duration><type>quarter</type>
        <tie type="stop"/>
        <lyric number="1"><syllabic>end</syllabic><text>ba</text></lyric>
      </note>
      <barline location="right"><bar-style>light-heavy</bar-style></barline>
    </measure>
    <measure number="2">
      <note>
        <pitch><step>G</step><octave>4</octave></pitch>
        <duration>96</duration><type>quarter</type><voice>1</voice>
        <lyric number="1"><syllabic>single</syllabic><text>lar</text></lyric>
      </note>
      <backup><duration>96</duration></backup>
      <note>
        <pitch><step>C</step><octave>5</octave></pitch>
        <duration>96</duration><type>quarter</type><voice>2</voice>
      </note>
      <forward><duration>96</duration></forward>
      <note>
        <pitch><step>A</step><octave>4</octave></pitch>
        <duration>96</duration><type>quarter</type><voice>2</voice>
        <lyric number="1"><syllabic>single</syllabic><text>de</text></lyric>
      </note>
      <sound tempo="104"/>
      <barline location="right"><bar-style>light-heavy</bar-style></barline>
    </measure>
  </part>
</score-partwise>
"""
    (OUT / "MusicXml-Partwise.musicxml").write_text(partwise, encoding="utf-8")

    timewise = """<?xml version="1.0" encoding="UTF-8"?>
<score-timewise version="4.0">
  <part-list><score-part id="P1"><part-name>Timewise Voice</part-name></score-part></part-list>
  <measure number="1">
    <attributes><divisions>480</divisions><time><beats>4</beats><beat-type>4</beat-type></time></attributes>
    <part id="P1">
      <note><pitch><step>C</step><octave>4</octave></pitch><duration>480</duration>
        <lyric><syllabic>single</syllabic><text>time</text></lyric></note>
      <note><pitch><step>D</step><octave>4</octave></pitch><duration>480</duration>
        <lyric><syllabic>single</syllabic><text>wise</text></lyric></note>
    </part>
  </measure>
  <measure number="2">
    <part id="P1">
      <note><pitch><step>E</step><octave>4</octave></pitch><duration>960</duration>
        <lyric><syllabic>single</syllabic><text>score</text></lyric></note>
    </part>
  </measure>
</score-timewise>
"""
    (OUT / "MusicXml-Timewise.musicxml").write_text(timewise, encoding="utf-8")

    container = """<?xml version="1.0" encoding="UTF-8"?>
<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
  <rootfiles><rootfile full-path="score.musicxml" media-type="application/vnd.recordare.musicxml+xml"/></rootfiles>
</container>
"""
    with zipfile.ZipFile(OUT / "MusicXml-Compressed.mxl", "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("META-INF/container.xml", container)
        archive.writestr("score.musicxml", partwise)
        archive.writestr("readme.txt", "keep this extra zip entry")

    ufdata = {
        "formatVersion": 1,
        "project": {
            "name": "UtaFormatix Demo",
            "tracks": [
                {
                    "name": "Lead",
                    "notes": [
                        {"key": 60, "tickOn": 0, "tickOff": 480, "lyric": "あ", "phoneme": "a"},
                        {"key": 62, "tickOn": 480, "tickOff": 960, "lyric": "い", "phoneme": None},
                        {"key": 64, "tickOn": 960, "tickOff": 1440, "lyric": "う", "phoneme": None},
                    ],
                    "x_track": "keep-track",
                }
            ],
            "timeSignatures": [{"measurePosition": 0, "numerator": 4, "denominator": 4}],
            "tempos": [{"tickPosition": 0, "bpm": 120}, {"tickPosition": 1920, "bpm": 100}],
            "measurePrefix": 0,
            "x_project": "keep-project",
        },
    }
    (OUT / "UfData-Demo.ufdata").write_text(
        json.dumps(ufdata, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
    )


def vpr():
    def track(name, notes, track_type=2, extra=None):
        data = {
            "type": track_type,
            "name": name,
            "color": 1,
            "busNo": 0,
            "isFolded": False,
            "height": 0,
            "volume": {"isFolded": True, "height": 0, "events": [{"pos": 0, "value": 0}]},
            "panpot": {"isFolded": True, "height": 0, "events": [{"pos": 0, "value": 0}]},
            "isMuted": False,
            "isSoloMode": False,
            "parts": [
                {
                    "name": "Part 1",
                    "pos": 0,
                    "duration": 7680,
                    "styleName": "",
                    "voice": {"compID": "MIKU"},
                    "notes": notes,
                }
            ],
        }
        if extra:
            data.update(extra)
        return data

    def note(pos, duration, number, lyric, phoneme="", extra=None):
        data = {
            "pos": pos,
            "duration": duration,
            "number": number,
            "lyric": lyric,
            "phoneme": phoneme,
            "velocity": 64,
        }
        if extra:
            data.update(extra)
        return data

    v5 = {
        "version": {"major": 5, "minor": 0, "revision": 0},
        "vender": "Yamaha Corporation",
        "title": "VokalEdit VPR Demo",
        "resolution": 960,
        "masterTrack": {
            "samplingRate": 44100,
            "loop": {"isEnabled": False, "begin": 0, "end": 0},
            "tempo": {
                "isFolded": False,
                "height": 0,
                "global": {"isEnabled": False, "value": 12000},
                "events": [{"pos": 0, "value": 12000}, {"pos": 3840, "value": 10000}],
            },
            "timeSig": {"isFolded": False, "events": [{"bar": 0, "numer": 4, "denom": 4}]},
            "volume": {"isFolded": True, "height": 0, "events": [{"pos": 0, "value": 0}]},
        },
        "voices": [{"compID": "MIKU", "name": "Hatsune Miku"}],
        "tracks": [
            track(
                "Lead",
                [
                    note(0, 960, 60, "ら", "4 a", {"customNote": "keep-note"}),
                    note(960, 960, 62, "らら", "4 a"),
                ],
                extra={"customTrack": "keep-track"},
            ),
            track("Harmony", [note(0, 960, 55, "は", "h a")]),
            {
                "type": 1,
                "name": "Audio",
                "parts": [{"name": "Take", "pos": 0, "wav": "Project/Audio/take.wav"}],
            },
        ],
    }
    # A second part on the lead track, to test part-relative positions.
    v5["tracks"][0]["parts"].append(
        {
            "name": "Part 2",
            "pos": 3840,
            "duration": 1920,
            "styleName": "",
            "voice": {"compID": "MIKU"},
            "notes": [note(0, 960, 64, "る", "4 u")],
        }
    )

    manifest = json.dumps({"version": "5.0.0", "entries": ["Project/sequence.json"]}, indent=2)
    with zipfile.ZipFile(OUT / "Vocaloid5-Demo.vpr", "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("Project/sequence.json", json.dumps(v5, ensure_ascii=False, indent=2))
        archive.writestr("Project/manifest.json", manifest)
        archive.writestr("Project/Audio/take.wav", b"not really audio")
        archive.writestr("Project/notes.txt", "keep this entry")

    v6a = {
        "version": {"major": 6, "minor": 5, "revision": 1},
        "vender": "Yamaha Corporation",
        "title": "V6 Multi Sequence",
        "masterTrack": {
            "samplingRate": 48000,
            "tempo": {"events": [{"pos": 0, "value": 12000}]},
            "timeSig": {"events": [{"bar": 0, "numer": 4, "denom": 4}]},
        },
        "voices": [],
        "tracks": [track("Sequence One", [note(0, 480, 60, "one")])],
    }
    v6b = {
        "version": {"major": 6, "minor": 5, "revision": 1},
        "vender": "Yamaha Corporation",
        "title": "V6 Multi Sequence",
        "masterTrack": {
            "samplingRate": 48000,
            "tempo": {"events": [{"pos": 0, "value": 12000}]},
            "timeSig": {"events": [{"bar": 0, "numer": 4, "denom": 4}]},
        },
        "voices": [],
        "tracks": [track("Sequence Two", [note(0, 480, 64, "two")])],
    }
    with zipfile.ZipFile(OUT / "Vocaloid6-MultiSequence.vpr", "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("Project/sequence.json", json.dumps(v6a, ensure_ascii=False, indent=2))
        archive.writestr("Project/sequence2.json", json.dumps(v6b, ensure_ascii=False, indent=2))
        archive.writestr("Project/Audio/voice.wav", b"audio")

    broken = {
        "version": {"major": 6, "minor": 5, "revision": 1},
        "masterTrack": {"tempo": {"events": []}, "timeSig": {"events": []}},
        "tracks": [
            {
                "type": 2,
                "name": "Broken",
                "parts": [{"pos": 0, "notes": [{"duration": 480, "number": 60, "lyric": "a"}]}],
            }
        ],
    }
    with zipfile.ZipFile(OUT / "Vocaloid6-Broken.vpr", "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("Project/sequence.json", json.dumps(broken, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    ballad()
    project = chorus()
    utf16(project)
    vocaloid3()
    vocaloid4()
    vocaloid2()
    utau()
    midi()
    musicxml()
    vpr()
    for file in sorted(OUT.iterdir()):
        print(f"{file.name}: {file.stat().st_size} bytes")
