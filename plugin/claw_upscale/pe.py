"""Just enough PE parsing to list a binary's imported DLLs (normal + delay-load),
plus the Windows file version of a DLL. Reads headers and the import tables only."""
import ctypes
import struct


def _rva_mapper(sections):
    def to_offset(rva):
        for va, vsize, raw, rsize in sections:
            if va <= rva < va + max(vsize, rsize):
                return rva - va + raw
        return None
    return to_offset


def _cstring(f, offset, limit=256):
    f.seek(offset)
    data = f.read(limit)
    end = data.find(b"\0")
    return data[:end if end >= 0 else limit].decode("ascii", "replace")


def imports(path):
    """Return (machine, set_of_lowercase_dll_names). Empty set if unreadable."""
    names = set()
    try:
        with open(path, "rb") as f:
            head = f.read(0x40)
            if head[:2] != b"MZ":
                return None, names
            pe = struct.unpack_from("<I", head, 0x3C)[0]
            f.seek(pe)
            if f.read(4) != b"PE\0\0":
                return None, names
            machine, nsect, _, _, _, opt_size, _ = struct.unpack("<HHIIIHH", f.read(20))
            opt = f.read(opt_size)
            magic = struct.unpack_from("<H", opt, 0)[0]
            dd = 112 if magic == 0x20B else 96
            ndirs = struct.unpack_from("<I", opt, dd - 4)[0]
            dirs = [struct.unpack_from("<II", opt, dd + 8 * i) for i in range(min(ndirs, 16))]
            sections = []
            for _ in range(nsect):
                s = f.read(40)
                vsize, va, rsize, raw = struct.unpack_from("<IIII", s, 8)
                sections.append((va, vsize, raw, rsize))
            to_offset = _rva_mapper(sections)
            # 1 = import table (20-byte descriptors, name RVA at +12)
            # 13 = delay import table (32-byte descriptors, name RVA at +4)
            for index, size, name_at in ((1, 20, 12), (13, 32, 4)):
                if index >= len(dirs) or not dirs[index][0]:
                    continue
                off = to_offset(dirs[index][0])
                if off is None:
                    continue
                for i in range(4096):
                    f.seek(off + i * size)
                    desc = f.read(size)
                    if len(desc) < size or not any(desc):
                        break
                    name_rva = struct.unpack_from("<I", desc, name_at)[0]
                    noff = to_offset(name_rva) if name_rva else None
                    if noff is not None:
                        names.add(_cstring(f, noff).lower())
            return machine, names
    except (OSError, struct.error):
        return None, names


_version = None


def file_version(path):
    """'a.b.c.d' from the VS_FIXEDFILEINFO of a DLL/EXE, or '' if none."""
    global _version
    try:
        if _version is None:
            _version = ctypes.WinDLL("version")
            _version.GetFileVersionInfoSizeW.argtypes = [ctypes.c_wchar_p, ctypes.c_void_p]
            _version.GetFileVersionInfoW.argtypes = [ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p]
            _version.VerQueryValueW.argtypes = [ctypes.c_void_p, ctypes.c_wchar_p,
                                                ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(ctypes.c_uint)]
        size = _version.GetFileVersionInfoSizeW(str(path), None)
        if not size:
            return ""
        buf = ctypes.create_string_buffer(size)
        if not _version.GetFileVersionInfoW(str(path), 0, size, buf):
            return ""
        ptr, length = ctypes.c_void_p(), ctypes.c_uint()
        if not _version.VerQueryValueW(buf, "\\", ctypes.byref(ptr), ctypes.byref(length)) or length.value < 52:
            return ""
        ms, ls = struct.unpack_from("<II", ctypes.string_at(ptr.value, 52), 8)
        return f"{ms >> 16}.{ms & 0xFFFF}.{ls >> 16}.{ls & 0xFFFF}"
    except (OSError, AttributeError):
        return ""
