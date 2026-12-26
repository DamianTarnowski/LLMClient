"""Verify the Android package's 64-bit native dependencies. Python 3, no downloads."""
import argparse
from collections import Counter
import json
from pathlib import Path
import struct
import zipfile

REQUIRED = {
    "libtokenizer_rust.so", "libc++_shared.so", "libe_sqlcipher.so",
    "libggml-base.so", "libggml-cpu.so", "libggml.so", "libllama.so", "libmtmd.so",
    "libonnxruntime.so", "libonnxruntime-genai.so", "libllm_inference_engine_jni.so",
}
MACHINES = {"arm64-v8a": 183, "x86_64": 62}


def check(condition, message):
    if not condition:
        raise ValueError(message)


def verify_elf(library, abi, path):
    # Both ABIs use the ELF64 little-endian file and program headers.
    header = library.read(64)
    check(len(header) == 64 and header[:6] == b"\x7fELF\x02\x01", f"{path} is not a 64-bit ELF")
    machine, = struct.unpack_from("<H", header, 18)
    check(machine == MACHINES[abi], f"{path} targets a different ABI")
    offset, = struct.unpack_from("<Q", header, 32)
    size, count = struct.unpack_from("<HH", header, 54)
    check(size >= 56 and count, f"{path} has no program headers")
    loads = 0
    for i in range(count):
        library.seek(offset + i * size)
        segment = library.read(56)
        check(len(segment) == 56, f"{path} has an incomplete program header")
        kind, _, file_offset, address, _, _, _, alignment = struct.unpack("<IIQQQQQQ", segment)
        if kind == 1:  # PT_LOAD
            check(alignment >= 16384 and file_offset % 16384 == address % 16384,
                  f"{path} has a load segment incompatible with 16 KiB pages")
            loads += 1
    check(loads, f"{path} has no loadable segments")


def verify(apk, expected):
    counts = {}
    with zipfile.ZipFile(apk) as archive:
        files = archive.infolist()
        names = Counter(item.filename for item in files)
        check("AndroidManifest.xml" in names, "Expected an Android APK")
        check("assets/tokenizer_rust.dll" not in names, "Found a Windows tokenizer in the Android assets")
        check("assets/third-party/llama-LICENSE.txt" in names, "Missing the native engine license")
        abis = {name.split("/")[1] for name in names if name.startswith("lib/") and name.endswith(".so")}
        check(abis == expected, f"Expected {sorted(expected)}, found {sorted(abis)}")
        for abi in sorted(abis):
            prefix = f"lib/{abi}/"
            selected = [item for item in files if item.filename.startswith(prefix) and item.filename.endswith(".so")]
            missing = REQUIRED - {item.filename[len(prefix):] for item in selected}
            check(not missing, f"{abi} is missing {sorted(missing)}")
            for item in selected:
                name = item.filename
                check(names[name] == 1, f"Duplicate entry {name}")
                if item.compress_type == zipfile.ZIP_STORED:
                    with apk.open("rb") as stream:
                        stream.seek(item.header_offset + 26)
                        filename_length, extra_length = struct.unpack("<HH", stream.read(4))
                        start = item.header_offset + 30 + filename_length + extra_length
                        check(start % 16384 == 0, f"{name} needs 16 KiB ZIP alignment")
                with archive.open(item) as library:
                    verify_elf(library, abi, name)
            counts[abi] = len(selected)
    return counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("apk", type=Path)
    parser.add_argument("--abi", choices=sorted(MACHINES), action="append",
                        help="Expected ABI. Repeat for a universal APK. Default: both.")
    args = parser.parse_args()
    try:
        counts = verify(args.apk, set(args.abi or MACHINES))
    except (OSError, ValueError, zipfile.BadZipFile, struct.error) as error:
        parser.error(str(error))
    print(json.dumps({"libraries": counts, "page_bytes": 16384}, sort_keys=True))


if __name__ == "__main__":
    main()
