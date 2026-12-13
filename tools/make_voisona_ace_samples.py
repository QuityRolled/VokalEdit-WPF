from pathlib import Path
import json
import zipfile

OUT = Path(__file__).resolve().parents[1] / "samples"
OUT.mkdir(exist_ok=True)


def voisona_track(name, singer, notes, unknown=True):
    return {
        "Name": name,
        "Type": 0,
        "Volume": 0,
        "Pan": 0,
        "PluginData": {
            "StateInformation": {
                "VoiceInformation": [{"CharacterName": singer, "Language": "ja_JP"}],
                "Song": [
                    {
                        "Tempo": [{"Sound": [{"Clock": 0, "Tempo": 120}]}],
                        "Beat": [{"Time": [{"Clock": 0, "Beats": 4, "BeatType": 4}]}],
                        "Score": [{"Note": notes}],
                    }
                ],
            }
        },
        **({"CustomTrack": "keep-track"} if unknown else {}),
    }


def vnote(clock, duration, step, octave, lyric, phoneme=None, extra=None):
    note = {
        "Clock": clock,
        "Duration": duration,
        "PitchStep": step,
        "PitchOctave": octave,
        "Lyric": lyric,
    }
    if phoneme:
        note["Phoneme"] = phoneme
    if extra:
        note["CustomNote"] = extra
    return note


lead_notes = [
    vnote(960, 960, 0, 4, "ら", "4 a", "keep-note"),
    vnote(1920, 960, 2, 4, "らら", "4 a"),
    vnote(2880, 960, 4, 4, "る", "4 u"),
]
harmony_notes = [vnote(0, 960, 5, 3, "は", "h a")]

demo = {
    "VersionOfAppFileSaved": "1.9.2.0",
    "Resolution": 960,
    "TSSolution": {
        "Tracks": [
            {"Track": [voisona_track("Lead", "Sato", lead_notes)]},
            {"Track": [voisona_track("Harmony", "Yuka", harmony_notes)]},
        ],
        "CustomRoot": {"keep": True},
    },
    "CustomContainer": "keep-container",
}
(OUT / "VoiSona-Demo.tssprj").write_text(
    json.dumps(demo, ensure_ascii=False, indent=2) + "\n", encoding="utf-8-sig"
)

shared = {
    "VersionOfAppFileSaved": "1.8.1.0",
    "TSSolution": {
        "Tracks": [{"Track": [voisona_track("Shared", "Mio", [vnote(960, 960, 7, 4, "し")])]}],
    },
}
with zipfile.ZipFile(OUT / "VoiSona-Shared.tssln", "w", zipfile.ZIP_DEFLATED) as archive:
    archive.writestr("Solution.json", json.dumps(shared, ensure_ascii=False, indent=2) + "\n")
    archive.writestr("Extra/track.txt", "keep this")
    archive.writestr("manifest.xml", '<?xml version="1.0"?><Manifest><Entry>Solution.json</Entry></Manifest>')
    archive.writestr("assets/voice.dat", b"\x00\x01voice")

mobile = {
    "VersionOfAppFileSaved": "2.0.0.0",
    "tracks": [
        {
            "Name": "Mobile",
            "Type": 0,
            "PluginData": {
                "StateInformation": {
                    "VoiceInformation": [{"CharacterName": "Hina"}],
                    "Song": [
                        {
                            "Score": [
                                {"Note": [vnote(960, 960, 9, 3, "も", "m o")]}
                            ]
                        }
                    ],
                }
            },
        }
    ],
}
(OUT / "VoiSona-Mobile.tsmsln").write_text(
    json.dumps(mobile, ensure_ascii=False, indent=2) + "\n", encoding="utf-8-sig"
)

ace_track = {
    "type": "sing",
    "name": "Lead",
    "singers": [{"singer": {"name": "Noa", "id": 1001}}],
    "patterns": [
        {
            "name": "Pattern 1",
            "pos": 0,
            "dur": 1920,
            "clipPos": 0,
            "clipDur": 1920,
            "notes": [
                {
                    "pos": 0,
                    "dur": 480,
                    "pitch": 60,
                    "lyric": "la",
                    "pronunciation": "l a",
                    "CustomNote": "keep-note",
                },
                {"pos": 480, "dur": 480, "pitch": 62, "lyric": "la"},
                {"pos": 960, "dur": 480, "pitch": 64, "lyric": "li"},
            ],
            "CustomPattern": "keep-pattern",
        }
    ],
    "extraInfo": {"keepTrack": True},
}
audio_track = {"type": "audio", "name": "Backing", "patterns": []}
ace_demo = {
    "version": 9,
    "versionRevision": 2,
    "beatsPerBar": 4,
    "resolution": 480,
    "tempos": [{"bpm": 120, "position": 0}],
    "timeSignatures": [{"barPos": 0, "numerator": 4, "denominator": 4}],
    "tracks": [ace_track, audio_track],
    "extraInfo": {"keepRoot": True},
    "customNested": {"a": [1, 2, 3], "b": {"c": True}},
}
with zipfile.ZipFile(OUT / "Ace-Demo.acep", "w", zipfile.ZIP_DEFLATED) as archive:
    archive.writestr("Project/project.json", json.dumps(ace_demo, ensure_ascii=False, indent=2) + "\n")
    archive.writestr("Project/audio.wav", b"not really audio")
    archive.writestr("Project/notes.txt", "keep this entry")
    archive.writestr("manifest.xml", '<?xml version="1.0"?><Manifest><Entry>Project/project.json</Entry></Manifest>')

ace_plain = {
    "version": 9,
    "beatsPerBar": 4,
    "tempos": [{"bpm": 96, "position": 0}],
    "timeSignatures": [{"barPos": 0, "numerator": 3, "denominator": 4}],
    "tracks": [
        {
            "type": "sing",
            "name": "Plain",
            "singers": [{"singer": {"name": "Kai"}}],
            "patterns": [
                {
                    "pos": 0,
                    "dur": 480,
                    "clipPos": 0,
                    "clipDur": 480,
                    "notes": [{"pos": 0, "dur": 480, "pitch": 65, "lyric": "pa"}],
                }
            ],
        }
    ],
}
(OUT / "Ace-Plain.acep").write_text(
    json.dumps(ace_plain, ensure_ascii=False, indent=2) + "\n", encoding="utf-8-sig"
)

ace_template = {
    "version": 9,
    "beatsPerBar": 4,
    "tempos": [{"bpm": 128, "position": 0}],
    "timeSignatures": [{"barPos": 0, "numerator": 4, "denominator": 4}],
    "tracks": [],
    "extraInfo": {"keepTemplate": True},
}
with zipfile.ZipFile(OUT / "Ace-Template.acet", "w", zipfile.ZIP_DEFLATED) as archive:
    archive.writestr("Template/template.json", json.dumps(ace_template, ensure_ascii=False, indent=2) + "\n")
    archive.writestr("Template/preview.txt", "keep preview")
    archive.writestr("Template/info.xml", '<?xml version="1.0"?><Template Name="Empty" />')

voisona_broken = {
    "VersionOfAppFileSaved": "1.9.2.0",
    "TSSolution": {
        "Tracks": [
            {
                "Track": [
                    {
                        "Name": "Broken",
                        "Type": 0,
                        "PluginData": {
                            "StateInformation": {
                                "Song": [
                                    {
                                        "Score": [
                                            {
                                                "Note": [
                                                    {
                                                        "Duration": 960,
                                                        "PitchStep": 0,
                                                        "PitchOctave": 4,
                                                        "Lyric": "bad",
                                                    }
                                                ]
                                            }
                                        ]
                                    }
                                ]
                            }
                        },
                    }
                ]
            }
        ]
    },
}
(OUT / "VoiSona-Broken.tssprj").write_text(
    json.dumps(voisona_broken, ensure_ascii=False, indent=2) + "\n", encoding="utf-8-sig"
)

ace_broken = {
    "version": 9,
    "beatsPerBar": 4,
    "tempos": [{"bpm": 120, "position": 0}],
    "timeSignatures": [{"barPos": 0, "numerator": 4, "denominator": 4}],
    "tracks": [
        {
            "type": "sing",
            "name": "Broken",
            "patterns": [
                {
                    "pos": 0,
                    "dur": 480,
                    "clipPos": 0,
                    "clipDur": 480,
                    "notes": [{"dur": 480, "pitch": 60, "lyric": "bad"}],
                }
            ],
        }
    ],
}
(OUT / "Ace-Broken.acep").write_text(
    json.dumps(ace_broken, ensure_ascii=False, indent=2) + "\n", encoding="utf-8-sig"
)
