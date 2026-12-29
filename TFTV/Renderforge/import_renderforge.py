"""import_renderforge.py <Renderforge clone> <TFTV project folder>
Copies the parts of Renderforge that TFTV carries (everything that is plain C#: no upscaling, frame generation, D3D12 or
native post pass) into TFTV/Renderforge/Upstream, moved to the namespace TFTV.Renderforge. Edits by hand belong in
TFTV/Renderforge/*.cs, never in Upstream: the next import overwrites it. Prints the csproj lines to have."""
import os, re, subprocess, sys

src, proj = sys.argv[1], sys.argv[2]
out = os.path.join(proj, "Renderforge", "Upstream")
WHOLE = ["PerfAiBoost", "PerfFastBoot", "PerfFixes", "PerfGcEngine", "PerfGcGeoscape", "PerfGcTactical", "PerfGpuBoost",
         "PerfLoadBoost", "PerfRender", "PerfTactical", "PerfUiGeo", "MipBias", "PixelPerfectUi", "QualityKnobs"]
commit = subprocess.check_output(["git", "-C", src, "log", "-1", "--format=%h %cs"], text=True).strip()
version = re.search(r"<Version>([\d.]+)</Version>", open(os.path.join(src, "Renderforge.csproj"), encoding="utf-8").read()).group(1)
HEAD = ("// Renderforge %s (%s) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge\n"
        "// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace%%s. Imported by script; don't edit here.\n") % (version, commit)

def cls(text, start):
    """The type that begins at `start` (its doc comment included), by brace matching outside strings and comments."""
    i = text.index("{", start); depth = 0; n = len(text)
    while i < n:
        c = text[i]
        if text.startswith("//", i): i = text.index("\n", i)
        elif text.startswith("/*", i): i = text.index("*/", i) + 1
        elif c == '"': 
            i += 1
            while text[i] != '"': i += 2 if text[i] == "\\" else 1
        elif c == "'":
            i += 1
            while text[i] != "'": i += 2 if text[i] == "\\" else 1
        elif c == "{": depth += 1
        elif c == "}":
            depth -= 1
            if depth == 0: return text[start:i + 1]
        i += 1
    raise SystemExit("unbalanced")

def write(name, text, note=""):
    text = text.replace("\r\n", "\n").replace("\r", "\n")
    text = re.sub(r"(?m)^namespace Renderforge\b", "namespace TFTV.Renderforge", text)
    text = re.sub(r"(?m)^using Renderforge\.Localization;\n", "", text)
    os.makedirs(out, exist_ok=True)
    with open(os.path.join(out, name + ".cs"), "w", encoding="utf-8", newline="\r\n") as f: f.write(HEAD % note + text)

for f in WHOLE:
    t = open(os.path.join(src, "src", f + ".cs"), encoding="utf-8-sig").read()
    note = ""
    if f == "QualityKnobs":
        t, n = re.subn(r"(?m)^ *QualityPanel\.Sync\(\);.*\n", "", t); assert n == 2, n
        note = ", the options screen rows"
    write(f, t, note)

pure = open(os.path.join(src, "src", "PureLogic.cs"), encoding="utf-8-sig").read()
usings = "".join(re.findall(r"(?m)^using [^;]+;\n", pure))
a = pure.index("    internal sealed class SaveMetaCacheEntry"); b = pure.index("    internal sealed class SaveMetaCacheStore")
write("SaveMetaCache", usings + "\nnamespace Renderforge\n{\n" + cls(pure, a) + "\n\n" + cls(pure, b) + "\n}\n", ", taken out of PureLogic.cs")

cfg = open(os.path.join(src, "src", "DlssConfig.cs"), encoding="utf-8-sig").read()
enums = [cls(cfg, cfg.index("    public enum " + e)) for e in ("VignetteMode", "ShadowResolutionMode", "AnisotropicMode", "ShadowCascadesMode")]
write("QualityModes", "namespace Renderforge\n{\n" + "\n\n".join(enums) + "\n}\n", ", taken out of DlssConfig.cs")

patches = open(os.path.join(src, "src", "Patches.cs"), encoding="utf-8-sig").read()
a = patches.index("    [HarmonyPatch(typeof(OptionsManager), \"InitVideoOptions\")]")
b = patches.index("    [HarmonyPatch(typeof(Sprite), nameof(Sprite.Create)")
write("Patches", "using System;\nusing HarmonyLib;\nusing PhoenixPoint.Common.Core;\nusing UnityEngine;\n\nnamespace Renderforge\n{\n" + cls(patches, a) + "\n\n" + cls(patches, b) + "\n}\n", ", two of the patches")

with open(os.path.join(src, "LICENSE"), encoding="utf-8") as f, open(os.path.join(proj, "Renderforge", "LICENSE"), "w", encoding="utf-8", newline="\n") as g: g.write(f.read())
for f in sorted(os.listdir(out)): print('    <Compile Include="Renderforge\\Upstream\\%s" />' % f)
