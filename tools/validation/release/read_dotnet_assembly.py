"""Read one managed assembly from the .NET 10 single-file package without running it."""

import argparse
from mmap import ACCESS_READ, mmap
from pathlib import Path
from struct import Struct
import zlib


# .NET 10 apphost v6.0 layout. The public HostModel types only write this format.
# https://github.com/dotnet/runtime/tree/v10.0.0/src/installer/managed/Microsoft.NET.HostModel/Bundle
BUNDLE_SIGNATURE = bytes.fromhex(
    "8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
OFFSET = Struct("<q")
HEADER = Struct("<IIi")
CONFIG_LOCATIONS = Struct("<qqqqQ")
ENTRY = Struct("<qqqB")
ASSEMBLY_TYPE = 1
MAX_ENTRIES = 16_384
MAX_STRING_BYTES = 4_096
MAX_ASSEMBLY_BYTES = 32 * 1024 * 1024


def read_exact(bundle, count):
    data = bundle.read(count)
    if len(data) != count:
        raise ValueError("Truncated .NET bundle manifest.")
    return data


def read_bundle_string(bundle):
    length = 0
    for shift in range(0, 35, 7):
        digit = read_exact(bundle, 1)[0]
        length |= (digit & 127) << shift
        if digit < 128:
            if not 0 < length <= MAX_STRING_BYTES:
                raise ValueError("Invalid .NET bundle manifest string length.")
            return read_exact(bundle, length).decode("utf-8", errors="strict")
    raise ValueError("Invalid .NET bundle manifest string length.")


def read_bundled_assembly(path: Path, member: str) -> bytes | None:
    """Return a named manifest assembly, or None if the valid manifest omits it."""
    with path.open("rb") as stream, mmap(stream.fileno(), 0, access=ACCESS_READ) as bundle:
        marker = bundle.find(BUNDLE_SIGNATURE)
        if marker < OFFSET.size or bundle.find(BUNDLE_SIGNATURE, marker + 1) != -1:
            raise ValueError("Expected one .NET apphost bundle marker.")
        payload_start = marker + len(BUNDLE_SIGNATURE)
        header_offset, = OFFSET.unpack_from(bundle, marker - OFFSET.size)
        if not payload_start <= header_offset <= len(bundle) - HEADER.size:
            raise ValueError("Invalid .NET bundle header offset.")
        bundle.seek(header_offset)
        major, minor, count = HEADER.unpack(read_exact(bundle, HEADER.size))
        if (major, minor) != (6, 0) or not 0 < count <= MAX_ENTRIES:
            raise ValueError("Expected a .NET 10 v6.0 bundle manifest.")
        read_bundle_string(bundle)  # Bundle ID.
        deps_offset, deps_size, config_offset, config_size, flags = CONFIG_LOCATIONS.unpack(
            read_exact(bundle, CONFIG_LOCATIONS.size))
        if flags & ~1 or any(
                (offset or length) and (offset < payload_start or length <= 0 or offset + length > header_offset)
                for offset, length in ((deps_offset, deps_size), (config_offset, config_size))):
            raise ValueError("Invalid .NET bundle configuration locations.")

        names = set()
        selected = None
        for _ in range(count):
            offset, length, compressed_length, kind = ENTRY.unpack(read_exact(bundle, ENTRY.size))
            name = read_bundle_string(bundle)
            if name in names:
                raise ValueError(f"Duplicate .NET bundle member: {name}")
            names.add(name)
            if (kind > 5 or length < 0 or compressed_length < 0 or offset < payload_start
                    or offset + (compressed_length or length) > header_offset):
                raise ValueError(f"Invalid .NET bundle member: {name}")
            if name.casefold() == member.casefold():
                if (name != member or kind != ASSEMBLY_TYPE or not 0 < length <= MAX_ASSEMBLY_BYTES
                        or compressed_length > MAX_ASSEMBLY_BYTES):
                    raise ValueError(f"Invalid bundled assembly: {name}")
                selected = offset, length, compressed_length

        if selected is None:
            return None
        offset, length, compressed_length = selected
        data = bundle[offset:offset + (compressed_length or length)]
        if compressed_length:
            decoder = zlib.decompressobj(-zlib.MAX_WBITS)
            try:
                data = decoder.decompress(data, length + 1)
            except zlib.error as error:
                raise ValueError(f"Invalid compressed bundled assembly: {member}") from error
            if not decoder.eof or decoder.unused_data or decoder.unconsumed_tail:
                raise ValueError(f"Invalid compressed bundled assembly: {member}")

        if len(data) != length or not data.startswith(b"MZ"):
            raise ValueError(f"Invalid bundled assembly payload: {member}")
        return data


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("app", type=Path)
    parser.add_argument("member")
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    try:
        content = read_bundled_assembly(args.app, args.member)
        if content is None:
            raise ValueError(f"The .NET bundle omits assembly '{args.member}'.")
        with args.output.open("xb") as stream:
            stream.write(content)
    except (OSError, ValueError) as error:
        parser.exit(1, f"Could not read the bundled assembly: {error}\n")


if __name__ == "__main__":
    main()
