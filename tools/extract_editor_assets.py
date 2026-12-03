#!/usr/bin/env python3
"""Extract browser thumbnails and Chinese names from the local STS2 Godot pack."""

import json
import os
import struct
import sys
from pathlib import Path

from PIL import Image
import texture2ddecoder

PACK = Path.home() / "Library/Application Support/Steam/steamapps/common/Slay the Spire 2/SlayTheSpire2.app/Contents/Resources/Slay the Spire 2.pck"
OUT = Path(__file__).resolve().parent / "map-editor" / "wwwroot" / "assets"
THUMB = 96


def read_directory(pack):
    with pack.open("rb") as handle:
        magic = handle.read(4)
        if magic != b"GDPC":
            raise SystemExit("not a Godot pack")
        version, major, minor, patch, flags = struct.unpack("<5I", handle.read(20))
        file_base = struct.unpack("<Q", handle.read(8))[0]
        directory = struct.unpack("<Q", handle.read(8))[0]
        if version != 3:
            raise SystemExit(f"unsupported pack version {version}")
        handle.seek(directory)
        count = struct.unpack("<I", handle.read(4))[0]
        files = {}
        for _ in range(count):
            length = struct.unpack("<I", handle.read(4))[0]
            raw = handle.read(length)
            path = raw.split(b"\x00", 1)[0].decode("utf-8")
            offset, size = struct.unpack("<QQ", handle.read(16))
            handle.read(16)
            flags = struct.unpack("<I", handle.read(4))[0]
            files[path] = (file_base + offset, size, flags)
    return files


def read_file(pack, files, path):
    offset, size, _flags = files[path]
    with pack.open("rb") as handle:
        handle.seek(offset)
        return handle.read(size)


def load_names(pack, files, folder):
    payload = json.loads(read_file(pack, files, f"localization/zhs/{folder}.json"))
    names = {}
    for key, value in payload.items():
        if key.endswith(".title") and key.count(".") == 1 and isinstance(value, str):
            names[key[:-6].lower()] = value
    return names


def decode_gst2(blob):
    if blob[:4] != b"GST2":
        raise ValueError("not GST2")
    width, height = struct.unpack_from("<II", blob, 8)
    riff = blob.find(b"RIFF")
    if riff >= 0 and blob[riff + 8:riff + 12] == b"WEBP":
        image = Image.open(__import__("io").BytesIO(blob[riff:]))
        return image.convert("RGBA")
    payload = blob[32:]
    if width % 4 or height % 4:
        raise ValueError(f"unaligned {width}x{height}")
    blocks = (width // 4) * (height // 4) * 16
    if len(payload) < blocks:
        raise ValueError("short BC7 payload")
    raw = texture2ddecoder.decode_bc3(payload[:blocks], width, height)
    return Image.frombytes("RGBA", (width, height), raw)


def save_thumb(image, destination):
    fitted = image.copy()
    fitted.thumbnail((THUMB, THUMB), Image.Resampling.LANCZOS)
    destination.parent.mkdir(parents=True, exist_ok=True)
    fitted.save(destination, "WEBP", quality=72, method=4)


def extract_kind(pack, files, source_prefix, imported_marker, folder):
    written = {}
    missing = []
    for path, (offset, size, flags) in files.items():
        if not path.startswith(source_prefix) or not path.endswith(".png.import"):
            continue
        entry = path[len(source_prefix):-11]
        if "/" in entry:
            continue
        text = read_file(pack, files, path).decode("utf-8", "replace")
        target = None
        for line in text.splitlines():
            if imported_marker in line and "res://" in line:
                target = line.split("res://", 1)[1].strip().strip('"')
                break
        if target is None or target not in files:
            missing.append(entry)
            continue
        try:
            image = decode_gst2(read_file(pack, files, target))
            save_thumb(image, OUT / folder / f"{entry}.webp")
            written[entry] = f"assets/{folder}/{entry}.webp"
        except Exception as error:
            missing.append(f"{entry}: {error}")
    return written, missing



def extract_potion_atlas(pack, files):
    import io
    import re
    atlas_import = read_file(pack, files, "images/atlases/potion_atlas.png.import").decode("utf-8", "replace")
    target = next(line.split("res://", 1)[1].strip().strip('"') for line in atlas_import.splitlines() if ".ctex" in line and "res://" in line)
    blob = read_file(pack, files, target)
    riff = blob.find(b"RIFF")
    atlas = Image.open(io.BytesIO(blob[riff:])).convert("RGBA")
    written = {}
    missing = []
    for path in files:
        if not path.startswith("images/atlases/potion_atlas.sprites/") or not path.endswith(".tres"):
            continue
        entry = Path(path).stem
        text = read_file(pack, files, path).decode("utf-8", "replace")
        match = re.search(r"region = Rect2\(([-0-9.]+), ([-0-9.]+), ([-0-9.]+), ([-0-9.]+)\)", text)
        if not match:
            missing.append(entry)
            continue
        x, y, width, height = [int(float(value)) for value in match.groups()]
        image = atlas.crop((x, y, x + width, y + height))
        save_thumb(image, OUT / "potions" / f"{entry}.webp")
        written[entry] = f"assets/potions/{entry}.webp"
    return written, missing

def main():
    if not PACK.exists():
        raise SystemExit(f"game pack not found: {PACK}")
    files = read_directory(PACK)
    cards, card_missing = extract_kind(
        PACK, files, "images/packed/card_portraits/", ".ctex", "cards")
    # card portraits are nested by character, so the generic extractor skips them.
    cards = {}
    card_missing = []
    for path in files:
        if not path.startswith("images/packed/card_portraits/") or not path.endswith(".png.import"):
            continue
        entry = Path(path).name[:-11]
        text = read_file(PACK, files, path).decode("utf-8", "replace")
        target = next((line.split("res://", 1)[1].strip().strip('"') for line in text.splitlines() if ".ctex" in line and "res://" in line), None)
        if target not in files:
            card_missing.append(entry)
            continue
        try:
            image = decode_gst2(read_file(PACK, files, target))
            save_thumb(image, OUT / "cards" / f"{entry}.webp")
            cards[entry] = f"assets/cards/{entry}.webp"
        except Exception as error:
            card_missing.append(f"{entry}: {error}")
    relics, relic_missing = {}, []
    potions, potion_missing = extract_potion_atlas(PACK, files)
    names = {
        "cards": load_names(PACK, files, "cards"),
        "relics": load_names(PACK, files, "relics"),
        "potions": load_names(PACK, files, "potions"),
        "events": load_names(PACK, files, "events"),
        "encounters": load_names(PACK, files, "encounters"),
    }
    manifest = {"cards": cards, "relics": relics, "potions": potions}
    (OUT / "manifest.json").write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    (OUT / "names.json").write_text(json.dumps(names, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"cards {len(cards)} missing {len(card_missing)}")
    print(f"relics {len(relics)} missing {len(relic_missing)}")
    print(f"potions {len(potions)} missing {len(potion_missing)}")
    if card_missing[:5] or relic_missing[:5] or potion_missing[:5]:
        print("sample missing", (card_missing + relic_missing + potion_missing)[:8])


if __name__ == "__main__":
    main()
