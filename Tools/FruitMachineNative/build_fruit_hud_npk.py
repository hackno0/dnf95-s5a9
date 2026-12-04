#!/usr/bin/env python3
"""
Builds DNF overlay NPK `!000_dnf95_fruit_hud_icon.NPK` containing
`sprite/interface2/hud/information_button/information_button_cn.img` with 3 new
20x20 ARGB8888 frames appended at indices 637, 638, 639 for Event 1186 (幸运水果机).
"""
import hashlib
import os
import struct
import zlib
from PIL import Image, ImageDraw, ImageFilter

NPK_MAGIC = b"NeoplePack_Bill\x00"
IMG_MAGIC = b"Neople Img File\x00"
NPK_NAME_KEY = (
    b"puchikon@neople dungeon and fighter DNF"
    b"DNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNF"
    b"DNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNF"
    b"DNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNF"
    b"DNF\x00"
)
# Ensure exact 256-byte XOR mask matching NeoplePack spec
NPK_NAME_KEY = (
    b"puchikon@neople dungeon and fighter "
    + b"DNF" * 73
    + b"\x00"
)
assert len(NPK_NAME_KEY) == 256, len(NPK_NAME_KEY)

ORIG_NPK = r"D:\BaiduNetdiskDownload\95JP一键端2.2.6\95JP2.2.1一键端\D95\ImagePacks2\sprite_interface2_hud_information_button.NPK"
TARGET_IMG_NAME = "sprite/interface2/hud/information_button/information_button_cn.img"
OUT_NPK = os.path.join(os.path.dirname(os.path.abspath(__file__)), "out", "!000_dnf95_fruit_hud_icon.NPK")
PREVIEW_PNG = r"C:\Users\Administrator\.gemini\antigravity\brain\ab7235c5-29ae-4cda-b536-13cb46d1b6bb\scratch\fruit_hud_icon_preview_4x.png"


def xor_name(name: str) -> bytes:
    raw = name.encode("ascii") + b"\x00"
    padded = raw.ljust(256, b"\x00")[:256]
    return bytes(a ^ b for a, b in zip(padded, NPK_NAME_KEY))


def read_original_img(npk_path: str) -> bytes:
    with open(npk_path, "rb") as f:
        data = f.read()
    cnt = struct.unpack_from("<I", data, 16)[0]
    for i in range(cnt):
        off, sz = struct.unpack_from("<II", data, 20 + i * 264)
        enc_name = data[20 + i * 264 + 8 : 20 + i * 264 + 264]
        name = bytes(a ^ b for a, b in zip(enc_name, NPK_NAME_KEY)).split(b"\x00", 1)[0].decode("ascii", "ignore")
        if name.lower() == TARGET_IMG_NAME:
            return data[off : off + sz]
    raise FileNotFoundError(f"Could not find {TARGET_IMG_NAME} in {npk_path}")


def draw_cherry_badge_20x20(mode: str) -> Image.Image:
    """
    Draw a crisp 20x20 DNF HUD emblem matching [E]/[周]/[✓]/[月]/[👑]:
    dark translucent outer halo + gold-bronze rounded square frame +
    deep burgundy arcade backdrop + twin bright glossy cherries & green leaf.
    mode: 'normal' | 'hover' | 'pressed'
    """
    S = 4  # 4x supersample (80x80 -> 20x20 Lanczos) for clean edges + hand-tuned pixel crispness
    W = 20 * S
    im = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)

    # Outer soft shadow matching DNF HUD icons (edges at 1..18 in 20px space)
    d.rounded_rectangle([1*S, 1*S, 19*S - 1, 19*S - 1], radius=3*S, fill=(0, 0, 0, 145))

    if mode == "hover":
        rim_outer = (255, 224, 130, 255)
        rim_inner = (214, 158, 52, 255)
        bg_top = (118, 28, 36, 255)
        bg_bot = (70, 14, 22, 255)
        c1, c2 = (255, 58, 68, 255), (235, 38, 52, 255)
        leaf_col = (110, 232, 95, 255)
        stem_col = (182, 245, 118, 255)
    elif mode == "pressed":
        rim_outer = (158, 126, 68, 255)
        rim_inner = (110, 84, 40, 255)
        bg_top = (68, 18, 24, 255)
        bg_bot = (44, 10, 16, 255)
        c1, c2 = (185, 36, 46, 255), (160, 26, 36, 255)
        leaf_col = (68, 168, 64, 255)
        stem_col = (116, 178, 76, 255)
    else:  # normal
        rim_outer = (228, 182, 84, 255)
        rim_inner = (162, 118, 40, 255)
        bg_top = (92, 22, 30, 255)
        bg_bot = (54, 12, 18, 255)
        c1, c2 = (238, 40, 54, 255), (210, 28, 42, 255)
        leaf_col = (84, 206, 76, 255)
        stem_col = (146, 224, 92, 255)

    # Outer gold beveled square (1..18)
    d.rounded_rectangle([1*S, 1*S, 18*S, 18*S], radius=2.5*S, fill=rim_outer, outline=(36, 22, 10, 255), width=S)
    d.rounded_rectangle([2*S, 2*S, 17*S, 17*S], radius=1.8*S, fill=bg_top, outline=rim_inner, width=S)
    # Lower half gradient darken
    d.rectangle([3*S, 10*S, 16*S, 16*S], fill=bg_bot)

    # Subtle inner top gloss line
    d.line([(3*S, 3*S), (16*S, 3*S)], fill=(255, 232, 160, 75), width=S//2)

    # Stems merging at top-center (x=10.5, y=4.2) down to two cherries
    d.line([(10*S, 4.5*S), (6.5*S, 10.5*S)], fill=stem_col, width=int(1.25*S))
    d.line([(10*S, 4.5*S), (13.2*S, 11.2*S)], fill=stem_col, width=int(1.25*S))

    # Crisp emerald leaf to top-right
    d.polygon([(10*S, 4.5*S), (13.8*S, 3.6*S), (15.5*S, 5.4*S), (12.2*S, 6.8*S)], fill=leaf_col)
    d.line([(10.5*S, 4.8*S), (14.4*S, 5.0*S)], fill=(195, 255, 160, 200), width=S//2)

    # Back-right cherry (slightly smaller/darker)
    d.ellipse([9.6*S, 10.0*S, 15.8*S, 16.0*S], fill=c2, outline=(75, 10, 18, 255), width=int(0.8*S))
    # Specular highlight on right cherry
    d.ellipse([11.0*S, 11.1*S, 12.6*S, 12.6*S], fill=(255, 210, 215, 230))

    # Front-left cherry (brighter hero cherry)
    d.ellipse([3.6*S, 9.2*S, 10.4*S, 15.8*S], fill=c1, outline=(75, 10, 18, 255), width=int(0.8*S))
    # Specular highlight on left cherry
    d.ellipse([5.0*S, 10.4*S, 6.9*S, 12.2*S], fill=(255, 230, 232, 245))
    d.point([(7*S, 12*S)], fill=(255, 255, 255, 255))

    out = im.resize((20, 20), Image.LANCZOS)
    return out


def encode_img_v2_with_appended_frames(orig_img: bytes, new_frames: list[tuple[Image.Image, int, int]]) -> bytes:
    assert orig_img[:16] == IMG_MAGIC
    orig_idx_sz, unk, ver, orig_fcnt = struct.unpack_from("<IIII", orig_img, 16)
    assert ver == 2, f"Expected IMG v2, got {ver}"

    orig_index_bytes = orig_img[32 : 32 + orig_idx_sz]
    orig_pixel_bytes = orig_img[32 + orig_idx_sz :]

    extra_index = bytearray()
    extra_pixels = bytearray()
    for im, ox, oy in new_frames:
        rgba = im.convert("RGBA")
        # DNF ARGB8888 (fmt=16) is BGRA byte order in memory
        bgra = rgba.tobytes("raw", "BGRA")
        comp = zlib.compress(bgra, 9)
        extra_index += struct.pack("<IIIIIIIII", 16, 6, 20, 20, len(comp), ox, oy, 20, 20)
        extra_pixels += comp

    new_idx_sz = orig_idx_sz + len(extra_index)
    new_fcnt = orig_fcnt + len(new_frames)
    header = IMG_MAGIC + struct.pack("<IIII", new_idx_sz, unk, ver, new_fcnt)
    return header + orig_index_bytes + extra_index + orig_pixel_bytes + extra_pixels


def build_single_img_npk(img_path_in_npk: str, img_bytes: bytes) -> bytes:
    cnt = 1
    header = NPK_MAGIC + struct.pack("<I", cnt)
    payload_off = len(header) + 264 + 32
    entry = struct.pack("<II", payload_off, len(img_bytes)) + xor_name(img_path_in_npk)
    table_part = header + entry
    aligned_len = (len(table_part) // 17) * 17
    digest = hashlib.sha256(table_part[:aligned_len]).digest()
    return table_part + digest + img_bytes


def main():
    orig_img = read_original_img(ORIG_NPK)
    _, _, _, orig_cnt = struct.unpack_from("<IIII", orig_img, 16)
    print(f"Original Information_button_cn.img: {orig_cnt} frames, {len(orig_img)} bytes")

    f_norm = draw_cherry_badge_20x20("normal")
    f_hover = draw_cherry_badge_20x20("hover")
    f_press = draw_cherry_badge_20x20("pressed")

    patched_img = encode_img_v2_with_appended_frames(orig_img, [
        (f_norm, 0, 0),   # frame 637: normal
        (f_hover, 0, 1),  # frame 638: hover/bright (matching 266/629 +1y)
        (f_press, 0, 0),  # frame 639: pressed
    ])
    npk_bytes = build_single_img_npk(TARGET_IMG_NAME, patched_img)

    os.makedirs(os.path.dirname(OUT_NPK), exist_ok=True)
    with open(OUT_NPK, "wb") as f:
        f.write(npk_bytes)

    # Save 4x visual preview
    sheet = Image.new("RGBA", (24 * 3, 24), (28, 26, 24, 255))
    sheet.paste(f_norm, (2, 2), f_norm)
    sheet.paste(f_hover, (26, 2), f_hover)
    sheet.paste(f_press, (50, 2), f_press)
    os.makedirs(os.path.dirname(PREVIEW_PNG), exist_ok=True)
    sheet.resize((sheet.width * 4, sheet.height * 4), Image.NEAREST).save(PREVIEW_PNG)

    # Self-verify parsed NPK
    with open(OUT_NPK, "rb") as f:
        chk = f.read()
    assert chk[:16] == NPK_MAGIC
    c = struct.unpack_from("<I", chk, 16)[0]
    assert c == 1
    off, sz = struct.unpack_from("<II", chk, 20)
    enc = chk[28:284]
    dec_name = bytes(a ^ b for a, b in zip(enc, NPK_NAME_KEY)).split(b"\x00", 1)[0].decode("ascii")
    assert dec_name == TARGET_IMG_NAME
    aligned = ((20 + 264) // 17) * 17
    assert chk[20 + 264 : 20 + 264 + 32] == hashlib.sha256(chk[:aligned]).digest()
    img_back = chk[off : off + sz]
    idx_sz, _, ver, fcnt = struct.unpack_from("<IIII", img_back, 16)
    assert fcnt == 640 and ver == 2 and idx_sz == 22932 + 108
    # Verify frames 637..639 decompress cleanly
    px_cursor = 32 + idx_sz
    pos = 32
    for fi in range(fcnt):
        fmt = struct.unpack_from("<I", img_back, pos)[0]
        if fmt == 0x11:
            pos += 8
        else:
            comp, w, h, dsz, *_ = struct.unpack_from("<IIIIIIII", img_back, pos + 4)
            if fi >= 637:
                raw = zlib.decompress(img_back[px_cursor : px_cursor + dsz]) if comp == 6 else img_back[px_cursor : px_cursor + dsz]
                assert len(raw) == w * h * 4 == 1600
            px_cursor += dsz
            pos += 36
    assert px_cursor == len(img_back)
    print(f"OK: wrote {OUT_NPK} ({len(npk_bytes)} B), frames=640 (637..639 verified), preview={PREVIEW_PNG}")


if __name__ == "__main__":
    main()
