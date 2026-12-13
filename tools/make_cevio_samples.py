from pathlib import Path
import zipfile

OUT = Path(__file__).resolve().parents[1] / "samples"
OUT.mkdir(exist_ok=True)


def note(clock, duration, step, octave, lyric, phonetic=None, extra=""):
    attrs = f'Clock="{clock}" PitchStep="{step}" PitchOctave="{octave}" Duration="{duration}" Lyric="{lyric}"'
    if phonetic:
        attrs += f' Phonetic="{phonetic}"'
    if extra:
        attrs += " " + extra
    return f"<Note {attrs} />"


def unit(group, cast, notes, start="00:00:00", duration="00:00:06", resolution=None, extra=""):
    song_attrs = 'Version="1.08"'
    if resolution:
        song_attrs += f' Resolution="{resolution}"'
    return f"""
      <Unit Version="1.0" Id="" Category="SingerSong" Group="{group}" StartTime="{start}" Duration="{duration}" CastId="{cast}" Language="Japanese" {extra}>
        <Song {song_attrs}>
          <Tempo><Sound Clock="0" Tempo="120" /></Tempo>
          <Beat><Time Clock="0" Beats="4" BeatType="4" /></Beat>
          <Score>
            {notes}
          </Score>
        </Song>
      </Unit>"""


def group(group_id, name, cast, extra=""):
    return f'<Group Version="1.0" Id="{group_id}" Category="SingerSong" Name="{name}" Color="#FFAF1F14" Volume="0" Pan="0" IsSolo="false" IsMuted="false" CastId="{cast}" Language="Japanese" {extra} />'


def scenario(units, groups, version="8.5.3.0", resolution=None, extra=""):
    return f"""<?xml version="1.0" encoding="utf-8"?>
<Scenario Code="7251BC4B6168E7B2992FA620BD3E1E77">
  <Generation>
    <Author Version="{version}" />
    <SVSS Version="6.3.0"><Dictionary Version="3.0.1" /><SoundSources /></SVSS>
  </Generation>
  <Sequence Id="">
    <Scene Id="">
      <Units>{units}
      </Units>
      <Groups>{groups}
      </Groups>
      <SoundSetting Rhythm="4/4" Tempo="120" MasterVolume="0" />
    </Scene>
  </Sequence>
</Scenario>"""


def definition(unit_xml, group_xml, version="8.3.17.0"):
    return f"""<?xml version="1.0" encoding="utf-8"?>
<Definition Id="">
  <Generation><Author Version="{version}" /></Generation>
  <Units>{unit_xml}
  </Units>
  <Groups>{group_xml}
  </Groups>
  <SoundSetting Rhythm="4/4" Tempo="120" MasterVolume="0" />
</Definition>"""


g1 = "11111111-1111-1111-1111-111111111111"
g2 = "22222222-2222-2222-2222-222222222222"
g3 = "33333333-3333-3333-3333-333333333333"

a = unit(
    g1,
    "CSNV-JPF-A",
    note(480, 480, 0, 4, "ら", "4 a", 'CustomNote="keep-note"')
    + note(960, 480, 2, 4, "らら", "4 a")
    + note(1440, 480, 4, 4, "る", "4 u"),
    resolution=480,
)
b = unit(g2, "CSNV-JPF-B", note(0, 480, 5, 3, "は", "h a"), resolution=480)
demo = scenario(
    a + b,
    group(g1, "Lead", "CSNV-JPF-A", 'CustomGroup="keep-group"') + group(g2, "Harmony", "CSNV-JPF-B"),
    resolution=480,
)
(OUT / "CeVio-Demo.ccs").write_text(demo, encoding="utf-8-sig", newline="\r\n")

single = definition(
    unit(g3, "CSNV-ENF-FP5", note(0, 480, 10, 3, "Ti") + note(480, 480, 0, 4, "Do"), resolution=960),
    group(g3, "Single", "CSNV-ENF-FP5"),
)
(OUT / "CeVio-Single.ccst").write_text(single, encoding="utf-8-sig", newline="\r\n")

# A ZIP project with a separate track XML entry. The extra files must survive.
zip_a = unit(g1, "CSNV-JPF-A", note(0, 480, 0, 4, "zip"), resolution=480)
zip_project = scenario(zip_a, group(g1, "Zipped", "CSNV-JPF-A"), resolution=480)
zip_track = definition(
    unit(g2, "CSNV-JPF-B", note(480, 480, 7, 4, "track"), resolution=480),
    group(g2, "External Track", "CSNV-JPF-B"),
)
with zipfile.ZipFile(OUT / "CeVio-Zip.ccs", "w", zipfile.ZIP_DEFLATED) as archive:
    archive.writestr("Project/Project.ccs", zip_project)
    archive.writestr("Project/External.ccst", zip_track)
    archive.writestr("Project/audio.wav", b"not really audio")
    archive.writestr("Project/notes.txt", "keep this entry")
    archive.writestr("Project/manifest.xml", '<?xml version="1.0"?><Manifest Version="1"><Entry>Project.ccs</Entry></Manifest>')

no_resolution = scenario(
    unit(g1, "CSNV-JPF-A", note(960, 480, 0, 4, "nores") + note(1440, 480, 2, 4, "nores2")),
    group(g1, "No Resolution", "CSNV-JPF-A"),
    version="7.0.23.1",
)
(OUT / "CeVio-NoResolution.ccs").write_text(no_resolution, encoding="utf-8-sig", newline="\r\n")

broken = scenario(
    f"""
      <Unit Version="1.0" Id="" Category="SingerSong" Group="{g1}" StartTime="00:00:00" Duration="00:00:06" CastId="CSNV-JPF-A" Language="Japanese">
        <Song Version="1.08">
          <Tempo><Sound Clock="0" Tempo="120" /></Tempo>
          <Beat><Time Clock="0" Beats="4" BeatType="4" /></Beat>
          <Score><Note Duration="480" PitchStep="0" PitchOctave="4" Lyric="broken" /></Score>
        </Song>
      </Unit>""",
    group(g1, "Broken", "CSNV-JPF-A"),
)
(OUT / "CeVio-Broken.ccs").write_text(broken, encoding="utf-8-sig", newline="\r\n")
