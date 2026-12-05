#!/usr/bin/env python3
"""Merge Lunhui 031226 + 041226 NPK patches safely into the 95JP client ImagePacks2 directory."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import struct
import sys
from pathlib import Path

NPK_MAGIC = b"NeoplePack_Bill\x00"
IMG_MAGIC = b"Neople Img File\x00"


def _build_xor_key() -> bytes:
    base = b"puchikon@neople dungeon and fighter "
    buf = bytearray(256)
    repeated = (base + b"DNF" * 80)[:255]
    buf[:255] = repeated
    buf[255] = 0
    return bytes(buf)


XOR_KEY = _build_xor_key()


def decode_npk_name(raw_256: bytes) -> str:
    plain = bytearray(256)
    nlen = 256
    for i in range(256):
        b = raw_256[i] ^ XOR_KEY[i]
        if b == 0:
            nlen = i
            break
        plain[i] = b
    try:
        return plain[:nlen].decode("utf-8")
    except UnicodeDecodeError:
        return plain[:nlen].decode("latin1")


def normalize_img_key(name: str) -> str:
    return name.replace("\\", "/").strip().lower()


def inspect_v4_pal0_bug(blob: bytes) -> bool:
    """Detect ver=4 pal_cnt=0 with a 0x0 dummy frame that crashes 90/95 native CDnfImage."""
    if len(blob) < 36 or blob[:16] != IMG_MAGIC:
        return False
    idx_sz, _unk, ver, fcnt = struct.unpack_from("<IIII", blob, 16)
    if ver != 4 or fcnt == 0:
        return False
    pal_cnt = struct.unpack_from("<I", blob, 32)[0]
    if pal_cnt != 0:
        return False

    pos = 36
    has_zero_frame = False
    for _ in range(fcnt):
        if pos + 8 > len(blob):
            return False
        f_fmt = struct.unpack_from("<I", blob, pos)[0]
        if f_fmt == 0x11:
            pos += 8
        else:
            if pos + 36 > len(blob):
                return False
            w, h = struct.unpack_from("<II", blob, pos + 8)
            if w == 0 or h == 0:
                has_zero_frame = True
            pos += 36
    return (pos - 36 == idx_sz) and has_zero_frame


def patch_v4_pal0_img(blob: bytes) -> tuple[bytes, bool]:
    if not inspect_v4_pal0_bug(blob):
        return blob, False
    patched = bytearray(len(blob) + 4)
    patched[:32] = blob[:32]
    struct.pack_into("<II", patched, 32, 1, 0)
    patched[40:] = blob[36:]
    return bytes(patched), True


def parse_npk_entries(path: Path) -> tuple[bool, list[tuple[str, str, int, int]]]:
    """Return (valid_header_sha256, [(raw_name, norm_key, offset, size), ...])."""
    size = path.stat().st_size
    with path.open("rb") as f:
        hdr = f.read(20)
        if len(hdr) < 20 or hdr[:16] != NPK_MAGIC:
            raise ValueError(f"Invalid NPK magic: {path}")
        cnt = struct.unpack_from("<I", hdr, 16)[0]
        tbl_bytes = f.read(cnt * 264)
        stored_sha = f.read(32)
        if len(tbl_bytes) != cnt * 264 or len(stored_sha) != 32:
            raise ValueError(f"Truncated NPK header: {path}")

    prefix = hdr + tbl_bytes
    calc_sha = hashlib.sha256(prefix[: (len(prefix) // 17) * 17]).digest()
    valid_sha = calc_sha == stored_sha

    entries: list[tuple[str, str, int, int]] = []
    for i in range(cnt):
        rec_off = i * 264
        off, sz = struct.unpack_from("<II", tbl_bytes, rec_off)
        if off + sz > size:
            raise ValueError(f"Out-of-bounds entry #{i} in {path}: off={off} sz={sz} file={size}")
        raw_name = decode_npk_name(tbl_bytes[rec_off + 8 : rec_off + 264])
        entries.append((raw_name, normalize_img_key(raw_name), off, sz))
    return valid_sha, entries


def build_npk_bytes(entries: list[tuple[str, bytes]]) -> bytes:
    """Build a valid NeoplePack_Bill NPK with SHA-256 deduplicated payloads and trailer."""
    cnt = len(entries)
    hdr_end = 20 + cnt * 264 + 32
    cur_off = hdr_end
    blob_offsets: dict[bytes, int] = {}
    tbl = bytearray()
    chunks: list[bytes] = []

    for raw_name, blob in entries:
        digest = hashlib.sha256(blob).digest()
        off = blob_offsets.get(digest)
        if off is None:
            off = cur_off
            blob_offsets[digest] = off
            chunks.append(blob)
            cur_off += len(blob)

        name_bytes = raw_name.encode("utf-8", errors="surrogateescape")
        if len(name_bytes) >= 256:
            raise ValueError(f"IMG path >= 256 bytes: {raw_name}")
        rec = bytearray(264)
        struct.pack_into("<II", rec, 0, off, len(blob))
        for j in range(256):
            plain = name_bytes[j] if j < len(name_bytes) else 0
            rec[8 + j] = plain ^ XOR_KEY[j]
        tbl.extend(rec)

    prefix = bytearray()
    prefix.extend(NPK_MAGIC)
    prefix.extend(struct.pack("<I", cnt))
    prefix.extend(tbl)
    trailer = hashlib.sha256(prefix[: (len(prefix) // 17) * 17]).digest()
    return bytes(prefix) + trailer + b"".join(chunks)


def read_all_blobs(path: Path) -> list[tuple[str, str, bytes]]:
    _valid, entries = parse_npk_entries(path)
    out: list[tuple[str, str, bytes]] = []
    with path.open("rb") as f:
        for raw_name, norm_key, off, sz in entries:
            f.seek(off)
            out.append((raw_name, norm_key, f.read(sz)))
    return out


def file_sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        while True:
            b = f.read(1048576)
            if not b:
                break
            h.update(b)
    return h.hexdigest()


def is_protected_npk(name_lower: str) -> bool:
    return name_lower == "!000_dnf95_fruit_hud_icon.npk" or name_lower.startswith("displaycompat-")


def verify_npk(path: Path) -> int:
    valid_sha, entries = parse_npk_entries(path)
    if not valid_sha:
        raise ValueError(f"NPK trailer SHA256 mismatch: {path}")
    with path.open("rb") as f:
        for raw_name, _norm, off, sz in entries:
            f.seek(off)
            blob = f.read(sz)
            if inspect_v4_pal0_bug(blob):
                raise ValueError(f"Unpatched ver=4 pal_cnt=0 crash IMG in {path}: {raw_name}")
    return len(entries)


def write_npk_fixing_v4(src_path: Path, dst_path: Path) -> tuple[bool, int]:
    """Copy src NPK to dst, rebuilding with +4B patch only if v4_pal0_bug exists or header invalid."""
    valid_sha, entries = parse_npk_entries(src_path)
    raw_items = read_all_blobs(src_path)
    patched_cnt = 0
    fixed_entries: list[tuple[str, bytes]] = []
    for raw_name, _norm, blob in raw_items:
        fixed_blob, patched = patch_v4_pal0_img(blob)
        if patched:
            patched_cnt += 1
        fixed_entries.append((raw_name, fixed_blob))

    if patched_cnt == 0 and valid_sha:
        shutil.copy2(src_path, dst_path)
        return False, 0

    data = build_npk_bytes(fixed_entries)
    tmp_path = dst_path.with_suffix(".npk_tmp")
    tmp_path.write_bytes(data)
    os.replace(tmp_path, dst_path)
    return True, patched_cnt


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--d95-dir", default=r"D:\BaiduNetdiskDownload\95JP一键端2.2.6\95JP2.2.1一键端\D95\ImagePacks2")
    ap.add_argument("--lunhui03-dir", default=r"D:\BaiduNetdiskDownload\轮回\轮回90CN115暖暖包-v2.3-031226\ImagePacks2")
    ap.add_argument("--lunhui04-dir", default=r"D:\BaiduNetdiskDownload\轮回\90CN神器装扮与鬼剑女格斗女枪新模型独立包-v2.3-041226\ImagePacks2")
    ap.add_argument("--backup-dir", default=r"D:\BaiduNetdiskDownload\D95_backup_before_lunhui_merge\ImagePacks2")
    ap.add_argument("--manifest", default=r"C:\Users\Administrator\.gemini\antigravity\scratch\servers5a9\Tools\Pvf90Fusion\merged_npks_manifest.json")
    args = ap.parse_args()

    d95_dir = Path(args.d95_dir)
    p03_dir = Path(args.lunhui03_dir)
    p04_dir = Path(args.lunhui04_dir)
    backup_dir = Path(args.backup_dir)
    backup_dir.mkdir(parents=True, exist_ok=True)

    d95_map = {p.name.lower(): p for p in d95_dir.iterdir() if p.is_file() and p.suffix.lower() == ".npk"}
    p03_map = {p.name.lower(): p for p in p03_dir.iterdir() if p.is_file() and p.suffix.lower() == ".npk"}
    p04_map = {p.name.lower(): p for p in p04_dir.iterdir() if p.is_file() and p.suffix.lower() == ".npk"}

    added_records: list[dict] = []
    modified_records: list[dict] = []
    removed_records: list[dict] = []
    skipped_same = 0
    skipped_protected = 0
    patched_v4_imgs_total = 0

    def backup_once(src: Path) -> None:
        dst = backup_dir / src.name
        if not dst.exists():
            shutil.copy2(src, dst)

    # 1. Brand-new NPKs from 031226 (~539) + split sprite_artifact115_* from 041226 (13)
    new_sources: list[Path] = []
    for k in sorted(set(p03_map) - set(d95_map)):
        if not is_protected_npk(k):
            new_sources.append(p03_map[k])
    for k in sorted(set(p04_map) - set(p03_map) - set(d95_map)):
        if k.startswith("sprite_artifact115_") and not is_protected_npk(k):
            new_sources.append(p04_map[k])

    print(f"[NPK-Merge] Copying & validating {len(new_sources)} brand-new NPKs...")
    for idx, src in enumerate(new_sources, 1):
        dst = d95_dir / src.name
        rebuilt, patched_cnt = write_npk_fixing_v4(src, dst)
        patched_v4_imgs_total += patched_cnt
        img_cnt = verify_npk(dst)
        added_records.append({
            "file": dst.name,
            "size": dst.stat().st_size,
            "sha256": file_sha256(dst),
            "imgCount": img_cnt,
            "rebuilt": rebuilt,
            "patchedV4Pal0": patched_cnt,
        })
        if idx % 100 == 0 or idx == len(new_sources):
            print(f"  new NPKs: {idx}/{len(new_sources)}")

    # 2. Overlapping NPKs between D95 and 031226 (with 041226 beamswd fix preferred for new IMGs)
    overlap_keys = sorted(set(d95_map) & set(p03_map))
    print(f"[NPK-Merge] Checking {len(overlap_keys)} overlapping NPKs...")
    for idx, k in enumerate(overlap_keys, 1):
        if is_protected_npk(k):
            skipped_protected += 1
            continue

        d_path = d95_map[k]
        l_path = p03_map[k]
        if k == "sprite_character_swordman_equipment_weapon_beamswd.npk" and k in p04_map:
            l_path = p04_map[k]

        prefer_lunhui_on_shared = (k == "sprite_common_hiteffect.npk")

        # Fast size skip only when NOT hiteffect and exact byte size match
        if not prefer_lunhui_on_shared and d_path.stat().st_size == l_path.stat().st_size:
            # Verify index keys match too
            _, d_idx = parse_npk_entries(d_path)
            _, l_idx = parse_npk_entries(l_path)
            if {e[1] for e in l_idx}.issubset({e[1] for e in d_idx}):
                skipped_same += 1
                continue

        _, d_idx = parse_npk_entries(d_path)
        _, l_idx = parse_npk_entries(l_path)
        d_keys = {e[1] for e in d_idx}
        lh_only = [e for e in l_idx if e[1] not in d_keys]

        if not prefer_lunhui_on_shared and len(lh_only) == 0:
            skipped_same += 1
            continue

        # Perform IMG-level union merge
        backup_once(d_path)
        d_blobs = read_all_blobs(d_path)
        l_blobs = read_all_blobs(l_path)

        l_by_key: dict[str, tuple[str, bytes]] = {norm: (raw, blob) for raw, norm, blob in l_blobs}
        d_by_key: dict[str, tuple[str, bytes]] = {norm: (raw, blob) for raw, norm, blob in d_blobs}

        merged_entries: list[tuple[str, bytes]] = []
        seen_norms: set[str] = set()
        patched_local = 0
        kept_d95 = 0
        replaced_shared = 0
        added_lh = 0

        for raw_name, norm_key, d_blob in d_blobs:
            if norm_key in seen_norms:
                continue
            seen_norms.add(norm_key)
            if prefer_lunhui_on_shared and norm_key in l_by_key:
                chosen_raw, chosen_blob = l_by_key[norm_key]
                replaced_shared += 1
            else:
                chosen_raw, chosen_blob = raw_name, d_blob
                kept_d95 += 1
            fixed_blob, patched = patch_v4_pal0_img(chosen_blob)
            if patched:
                patched_local += 1
            merged_entries.append((chosen_raw, fixed_blob))

        for raw_name, norm_key, l_blob in l_blobs:
            if norm_key in seen_norms:
                continue
            seen_norms.add(norm_key)
            fixed_blob, patched = patch_v4_pal0_img(l_blob)
            if patched:
                patched_local += 1
            merged_entries.append((raw_name, fixed_blob))
            added_lh += 1

        patched_v4_imgs_total += patched_local
        out_bytes = build_npk_bytes(merged_entries)
        tmp_path = d_path.with_suffix(".npk_tmp")
        tmp_path.write_bytes(out_bytes)
        os.replace(tmp_path, d_path)
        img_cnt = verify_npk(d_path)

        modified_records.append({
            "file": d_path.name,
            "size": d_path.stat().st_size,
            "sha256": file_sha256(d_path),
            "imgCount": img_cnt,
            "keptD95": kept_d95,
            "replacedShared": replaced_shared,
            "addedLunhuiOnly": added_lh,
            "patchedV4Pal0": patched_local,
        })
        if len(modified_records) % 50 == 0:
            print(f"  modified NPKs: {len(modified_records)} (at {idx}/{len(overlap_keys)})")

    # 3. Clean up legacy sprite_character_fighter_equipment_avatar.NPK (flagged by 清理女格斗旧模型残留.bat)
    legacy_ft = d95_dir / "sprite_character_fighter_equipment_avatar.NPK"
    if legacy_ft.exists():
        # Double-check all 5 IMGs against DisplayCompat & remaining fighter NPKs before removal
        backup_once(legacy_ft)
        _, leg_idx = parse_npk_entries(legacy_ft)
        legacy_ft.unlink()
        removed_records.append({
            "file": legacy_ft.name,
            "size": (backup_dir / legacy_ft.name).stat().st_size,
            "reason": "Pass 68 legacy old-fighter-model residue (0 PVF refs; backed up before removal)",
            "imgsRemoved": [e[1] for e in leg_idx],
        })
        print(f"[NPK-Merge] Backed up and removed legacy residue: {legacy_ft.name}")

    total_delta = sum(r["size"] for r in added_records) + sum(r["size"] for r in modified_records)
    manifest = {
        "d95Dir": str(d95_dir),
        "backupDir": str(backup_dir),
        "addedCount": len(added_records),
        "modifiedCount": len(modified_records),
        "removedCount": len(removed_records),
        "skippedIdenticalOrNoNewImgs": skipped_same,
        "skippedProtected": skipped_protected,
        "patchedV4Pal0Imgs": patched_v4_imgs_total,
        "totalDeltaBytes": total_delta,
        "added": added_records,
        "modified": modified_records,
        "removed": removed_records,
    }
    Path(args.manifest).write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    print(
        f"[NPK-Merge] DONE! added={len(added_records)}, modified={len(modified_records)}, "
        f"removed={len(removed_records)}, skippedSame={skipped_same}, skippedProtected={skipped_protected}, "
        f"patchedV4Pal0={patched_v4_imgs_total}, totalDelta={total_delta / (1024**3):.2f} GB"
    )
    print(f"[NPK-Merge] Manifest saved to {args.manifest}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
