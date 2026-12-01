#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
极简 .NET 元数据解析器（ECMA-335 子集）
用途：从 EFT 的 Assembly-CSharp.dll 里读出指定类型的字段/方法签名，
      供编写 Harmony 补丁时确定 hook 点。只读，不修改任何文件。
"""
import struct, sys, os

class MD:
    def __init__(self, path):
        self.data = open(path, "rb").read()
        self._parse_pe()
        self._parse_metadata()

    # ---------- PE ----------
    def _u16(self, off): return struct.unpack_from("<H", self.data, off)[0]
    def _u32(self, off): return struct.unpack_from("<I", self.data, off)[0]

    def _parse_pe(self):
        d = self.data
        e_lfanew = self._u32(0x3C)
        assert d[e_lfanew:e_lfanew+4] == b"PE\0\0", "not PE"
        coff = e_lfanew + 4
        nsec = self._u16(coff + 2)
        optsize = self._u16(coff + 16)
        opt = coff + 20
        magic = self._u16(opt)
        self.pe32plus = (magic == 0x20B)
        dd = opt + (112 if self.pe32plus else 96)
        # DataDirectory[14] = CLI header
        self.cli_rva = self._u32(dd + 14 * 8)
        self.cli_size = self._u32(dd + 14 * 8 + 4)
        # sections
        sec = opt + optsize
        self.sections = []
        for i in range(nsec):
            o = sec + i * 40
            name = d[o:o+8].rstrip(b"\0").decode("latin1")
            vsize = self._u32(o + 8)
            vaddr = self._u32(o + 12)
            rawsize = self._u32(o + 16)
            rawptr = self._u32(o + 20)
            self.sections.append((vaddr, vsize, rawptr, rawsize))
        self._cli_off = self.rva2off(self.cli_rva)

    def rva2off(self, rva):
        for vaddr, vsize, rawptr, rawsize in self.sections:
            if vaddr <= rva < vaddr + max(vsize, rawsize):
                return rawptr + (rva - vaddr)
        raise ValueError("bad rva 0x%x" % rva)

    # ---------- metadata ----------
    def _parse_metadata(self):
        d = self.data
        off = self._cli_off
        md_rva = self._u32(off + 8)
        md_off = self.rva2off(md_rva)
        assert d[md_off:md_off+4] == b"BSJB", "no metadata root"
        ver_len = self._u32(md_off + 12)
        p = md_off + 16 + ver_len
        p += 2  # flags
        nstreams = self._u16(p); p += 2
        self.streams = {}
        for _ in range(nstreams):
            s_off = self._u32(p); s_size = self._u32(p+4); p += 8
            end = d.index(b"\0", p)
            name = d[p:end].decode("latin1")
            p = end + 1
            while (p - md_off) % 4 != 0:
                p += 1
            self.streams[name] = (md_off + s_off, s_size)
        self._parse_tables()

    # table schema
    TABLES = {
        0x00: [("u2","Generation"),("string","Name"),("guid","Mvid"),("guid","EncId"),("guid","EncBaseId")],
        0x01: [("ResolutionScope",""),("string","Name"),("string","Namespace")],
        0x02: [("u4","Flags"),("string","Name"),("string","Namespace"),("TypeDefOrRef",""),("tField",""),("tMethodDef","")],
        0x03: [("tField","")],
        0x04: [("u2","Flags"),("string","Name"),("blob","Signature")],
        0x05: [("tMethodDef","")],
        0x06: [("u4","RVA"),("u2","ImplFlags"),("u2","Flags"),("string","Name"),("blob","Signature"),("tParam","")],
        0x07: [("tParam","")],
        0x08: [("u2","Flags"),("u2","Sequence"),("string","Name")],
        0x09: [("tTypeDef",""),("TypeDefOrRef","")],
        0x0A: [("MemberRefParent",""),("string","Name"),("blob","Signature")],
        0x0B: [("u2","Type"),("HasConstant",""),("blob","Value")],
        0x0C: [("HasCustomAttribute",""),("CustomAttributeType",""),("blob","Value")],
        0x0D: [("HasFieldMarshal",""),("blob","NativeType")],
        0x0E: [("u2","Action"),("HasDeclSecurity",""),("blob","PermissionSet")],
        0x0F: [("u2","PackingSize"),("u4","ClassSize"),("tTypeDef","")],
        0x10: [("u4","Offset"),("tField","")],
        0x11: [("blob","Signature")],
        0x12: [("tTypeDef",""),("tEvent","")],
        0x13: [("tEvent","")],
        0x14: [("u2","EventFlags"),("string","Name"),("TypeDefOrRef","")],
        0x15: [("tTypeDef",""),("tProperty","")],
        0x16: [("tProperty","")],
        0x17: [("u2","Flags"),("string","Name"),("blob","Type")],
        0x18: [("u2","Semantics"),("tMethodDef",""),("HasSemantics","")],
        0x19: [("tTypeDef",""),("MethodDefOrRef",""),("MethodDefOrRef","")],
        0x1A: [("string","Name")],
        0x1B: [("blob","Signature")],
        0x1C: [("u2","MappingFlags"),("MemberForwarded",""),("string","ImportName"),("tModuleRef","")],
        0x1D: [("u4","RVA"),("tField","")],
        0x1E: [("u4",""),("u4","")],
        0x1F: [("u4","")],
        0x20: [("u4","HashAlgId"),("u2","Major"),("u2","Minor"),("u2","Build"),("u2","Revision"),("u4","Flags"),("blob","PublicKey"),("string","Name"),("string","Culture")],
        0x21: [("u4","")],
        0x22: [("u4",""),("u4",""),("u4","")],
        0x23: [("u2","Major"),("u2","Minor"),("u2","Build"),("u2","Revision"),("u4","Flags"),("blob","PublicKeyOrToken"),("string","Name"),("string","Culture"),("blob","HashValue")],
        0x24: [("u4",""),("tAssemblyRef","")],
        0x25: [("u4",""),("u4",""),("u4",""),("tAssemblyRef","")],
        0x26: [("u4","Flags"),("string","Name"),("blob","HashValue")],
        0x27: [("u4","Flags"),("u4","TypeDefId"),("string","TypeName"),("string","TypeNamespace"),("Implementation","")],
        0x28: [("u4","Offset"),("u4","Flags"),("string","Name"),("Implementation","")],
        0x29: [("tTypeDef",""),("tTypeDef","")],
        0x2A: [("u2","Number"),("u2","Flags"),("TypeOrMethodDef",""),("string","Name")],
        0x2B: [("MethodDefOrRef",""),("blob","Instantiation")],
        0x2C: [("tGenericParam",""),("TypeDefOrRef","")],
    }
    CODED = {
        "TypeDefOrRef": (["TypeDef","TypeRef","TypeSpec"], 2),
        "HasConstant": (["Field","Param","Property"], 2),
        "HasCustomAttribute": (["MethodDef","Field","TypeRef","TypeDef","Param","InterfaceImpl","MemberRef","Module","DeclSecurity","Property","Event","StandAloneSig","ModuleRef","TypeSpec","Assembly","AssemblyRef","File","ExportedType","ManifestResource","GenericParam","GenericParamConstraint","MethodSpec"], 5),
        "HasFieldMarshal": (["Field","Param"], 1),
        "HasDeclSecurity": (["TypeDef","MethodDef","Assembly"], 2),
        "MemberRefParent": (["TypeDef","TypeRef","ModuleRef","MethodDef","TypeSpec"], 3),
        "HasSemantics": (["Event","Property"], 1),
        "MethodDefOrRef": (["MethodDef","MemberRef"], 1),
        "MemberForwarded": (["Field","MethodDef"], 1),
        "Implementation": (["File","AssemblyRef","ExportedType"], 2),
        "CustomAttributeType": (["X0","X1","MethodDef","MemberRef","X4"], 3),
        "ResolutionScope": (["Module","ModuleRef","AssemblyRef","TypeRef"], 2),
        "TypeOrMethodDef": (["TypeDef","MethodDef"], 1),
    }
    TNAME2IDX = {"Module":0x00,"TypeRef":0x01,"TypeDef":0x02,"FieldPtr":0x03,"Field":0x04,"MethodPtr":0x05,
        "MethodDef":0x06,"ParamPtr":0x07,"Param":0x08,"InterfaceImpl":0x09,"MemberRef":0x0A,"Constant":0x0B,
        "CustomAttribute":0x0C,"FieldMarshal":0x0D,"DeclSecurity":0x0E,"ClassLayout":0x0F,"FieldLayout":0x10,
        "StandAloneSig":0x11,"EventMap":0x12,"EventPtr":0x13,"Event":0x14,"PropertyMap":0x15,"PropertyPtr":0x16,
        "Property":0x17,"MethodSemantics":0x18,"MethodImpl":0x19,"ModuleRef":0x1A,"TypeSpec":0x1B,"ImplMap":0x1C,
        "FieldRVA":0x1D,"EncLog":0x1E,"EncMap":0x1F,"Assembly":0x20,"AssemblyProcessor":0x21,"AssemblyOS":0x22,
        "AssemblyRef":0x23,"AssemblyRefProcessor":0x24,"AssemblyRefOS":0x25,"File":0x26,"ExportedType":0x27,
        "ManifestResource":0x28,"NestedClass":0x29,"GenericParam":0x2A,"MethodSpec":0x2B,"GenericParamConstraint":0x2C}

    def _parse_tables(self):
        d = self.data
        base = self.streams["#~"][0]
        self.strings_off = self.streams["#Strings"][0]
        self.blob_off = self.streams["#Blob"][0]
        p = base
        p += 4  # reserved
        p += 2  # version
        heap = d[p]; p += 1
        p += 1  # reserved
        valid = struct.unpack_from("<Q", d, p)[0]; p += 8
        sorted_ = struct.unpack_from("<Q", d, p)[0]; p += 8
        self.heap = heap
        self.str_size = 4 if (heap & 1) else 2
        self.guid_size = 4 if (heap & 2) else 2
        self.blob_size = 4 if (heap & 4) else 2
        self.rows = {}
        for i in range(64):
            if valid & (1 << i):
                self.rows[i] = self._u32(p); p += 4
        # row sizes
        self.off = {}
        for i in range(64):
            if valid & (1 << i):
                self.off[i] = p
                p += self._rowsize(i) * self.rows[i]
        self.valid = valid

    def _idx_size(self, tname):
        tidx = self.TNAME2IDX[tname]
        n = self.rows.get(tidx, 0)
        return 4 if n >= 65536 else 2

    def _coded_size(self, name):
        parts, bits = self.CODED[name]
        maxrows = max(self.rows.get(self.TNAME2IDX[t], 0) for t in parts if t in self.TNAME2IDX)
        return 4 if maxrows >= (1 << (16 - bits)) else 2

    def _col_size(self, t):
        if t == "u2": return 2
        if t == "u4": return 4
        if t == "string": return self.str_size
        if t == "guid": return self.guid_size
        if t == "blob": return self.blob_size
        if t in self.CODED: return self._coded_size(t)
        if t.startswith("t"): return self._idx_size(t[1:])
        return 0

    def _rowsize(self, i):
        return sum(self._col_size(c[0]) for c in self.TABLES[i])

    def _col_off(self, i, colname):
        o = self.off[i]
        for t, n in self.TABLES[i]:
            if n == colname: return o, t
            o += self._col_size(t)
        raise KeyError(colname)

    def col_off_by_index(self, i, idx):
        """按列序号取列偏移（列名为空的列只能用序号）"""
        o = self.off[i]
        for k, (t, n) in enumerate(self.TABLES[i]):
            if k == idx: return o, t
            o += self._col_size(t)
        raise IndexError(idx)

    def cell(self, table, row, colidx):
        o, t = self.col_off_by_index(table, colidx)
        o += (row - 1) * self._rowsize(table)
        if t == "u2": return self.u2(o)
        if t == "u4": return self.u4(o)
        return self.u2(o) if self._col_size(t) == 2 else self.u4(o)

    # ---------- readers ----------
    def str_at(self, idx):
        o = self.strings_off + idx
        e = self.data.index(b"\0", o)
        return self.data[o:e].decode("utf-8", "replace")

    def blob_at(self, idx):
        o = self.blob_off + idx
        b0 = self.data[o]
        if b0 & 0x80 == 0: ln = b0; o += 1
        elif b0 & 0xC0 == 0x80: ln = ((b0 & 0x3F) << 8) | self.data[o+1]; o += 2
        else: ln = ((b0 & 0x1F) << 24) | (self.data[o+1] << 16) | (self.data[o+2] << 8) | self.data[o+3]; o += 4
        return self.data[o:o+ln]

    def u2(self, o): return struct.unpack_from("<H", self.data, o)[0]
    def u4(self, o): return struct.unpack_from("<I", self.data, o)[0]

    def field(self, table, row, colname):
        """row is 1-based; returns raw int value"""
        o, t = self._col_off(table, colname)
        o += (row - 1) * self._rowsize(table)
        if t == "u2": return self.u2(o)
        if t == "u4": return self.u4(o)
        if t == "string": return self.u2(o) if self.str_size == 2 else self.u4(o)
        if t == "blob": return self.u2(o) if self.blob_size == 2 else self.u4(o)
        if t == "guid": return self.u2(o) if self.guid_size == 2 else self.u4(o)
        if t in self.CODED or t.startswith("t"):
            sz = self._col_size(t)
            return self.u2(o) if sz == 2 else self.u4(o)
        raise KeyError(t)

    # ---------- name resolution ----------
    def typedef_name(self, rid):
        if rid == 0: return "?"
        name = self.str_at(self.field(0x02, rid, "Name"))
        ns = self.str_at(self.field(0x02, rid, "Namespace"))
        return (ns + "." + name) if ns else name

    def typeref_name(self, rid):
        if rid == 0: return "?"
        name = self.str_at(self.field(0x01, rid, "Name"))
        ns = self.str_at(self.field(0x01, rid, "Namespace"))
        return (ns + "." + name) if ns else name

    def find_typedef(self, fullname):
        out = []
        for rid in range(1, self.rows.get(0x02, 0) + 1):
            if self.typedef_name(rid) == fullname:
                out.append(rid)
        return out

    # ---------- signature decoding ----------
    ELEM = {0x01:"void",0x02:"bool",0x03:"char",0x04:"sbyte",0x05:"byte",0x06:"short",0x07:"ushort",
            0x08:"int",0x09:"uint",0x0A:"long",0x0B:"ulong",0x0C:"float",0x0D:"double",0x0E:"string",
            0x16:"TypedReference",0x18:"IntPtr",0x19:"UIntPtr",0x1C:"object"}

    def _coded_decode(self, name, val):
        parts, bits = self.CODED[name]
        tag = val & ((1 << bits) - 1)
        rid = val >> bits
        if tag >= len(parts): return "?coded?"
        t = parts[tag]
        if t == "TypeDef": return self.typedef_name(rid)
        if t == "TypeRef": return self.typeref_name(rid)
        return f"{t}#{rid}"

    def read_type(self, blob, i):
        et = blob[i]; i += 1
        if et in self.ELEM: return self.ELEM[et], i
        if et == 0x0F:  # PTR
            t, i = self.read_type(blob, i); return t + "*", i
        if et == 0x10:  # BYREF
            t, i = self.read_type(blob, i); return "ref " + t, i
        if et in (0x11, 0x12):  # VALUETYPE / CLASS
            v = self._comp(blob, i); i = v[1]
            return self._coded_decode("TypeDefOrRef", v[0]), i
        if et == 0x13 or et == 0x1E:  # VAR / MVAR
            v = self._comp(blob, i); i = v[1]; return ("!%d" if et == 0x13 else "!!%d") % v[0], i
        if et == 0x14:  # ARRAY
            t, i = self.read_type(blob, i); v = self._comp(blob, i); i = v[1]
            n = v[0]
            for _ in range(n):
                v = self._comp(blob, i); i = v[1]
                v = self._comp(blob, i); i = v[1]
            return t + "[]", i
        if et == 0x15:  # GENERICINST
            kind = blob[i]; i += 1
            v = self._comp(blob, i); i = v[1]
            base = self._coded_decode("TypeDefOrRef", v[0])
            v = self._comp(blob, i); i = v[1]
            args = []
            for _ in range(v[0]):
                t, i = self.read_type(blob, i); args.append(t)
            return f"{base}<{', '.join(args)}>", i
        if et == 0x1D:  # SZARRAY
            t, i = self.read_type(blob, i); return t + "[]", i
        if et == 0x1B:  # FNPTR
            ret, i = self.method_sig_at(blob, i)
            return "fnptr " + ret, i
        if et in (0x1F, 0x20):  # CMOD_REQD / CMOD_OPT
            v = self._comp(blob, i); i = v[1]
            return self.read_type(blob, i)
        if et == 0x45:
            return self.read_type(blob, i)
        return f"<et 0x{et:02x}>", i

    def _comp(self, blob, i):
        b0 = blob[i]
        if b0 & 0x80 == 0: return b0, i + 1
        if b0 & 0xC0 == 0x80: return ((b0 & 0x3F) << 8) | blob[i+1], i + 2
        return ((b0 & 0x1F) << 24) | (blob[i+1] << 16) | (blob[i+2] << 8) | blob[i+3], i + 4

    def method_sig(self, sigidx):
        blob = self.blob_at(sigidx)
        ret, params, _i = self.method_sig_at(blob, 0)
        return ret, params

    def method_sig_at(self, blob, i):
        flags = blob[i]; i += 1
        # ECMA-335: GenericParamCount 仅在 GENERIC(0x10) 位设置时存在。
        # 注意：这里只有“个数”，泛型形参本身不在签名里，用到时以 !!n / !n 内联出现。
        if flags & 0x10:
            v = self._comp(blob, i); i = v[1]
        v = self._comp(blob, i); i = v[1]
        nparams = v[0]
        ret, i = self.read_type(blob, i)
        params = []
        for _ in range(nparams):
            t, i = self.read_type(blob, i); params.append(t)
        return ret, params, i

    def field_sig(self, sigidx):
        blob = self.blob_at(sigidx)
        i = 1  # 0x06
        t, _ = self.read_type(blob, i)
        return t

    def param_names(self, m):
        """返回方法 m 的参数名列表（按 Sequence 排序，跳过 Sequence=0 的返回值）"""
        nparam = self.rows.get(0x08, 0)
        nmeth = self.rows.get(0x06, 0)
        pstart = self.cell(0x06, m, 5)      # ParamList
        pend = self.cell(0x06, m + 1, 5) if m < nmeth else nparam + 1
        out = []
        for p in range(pstart, pend):
            if p == 0: continue
            seq = self.field(0x08, p, "Sequence")
            if seq == 0: continue
            nm = self.str_at(self.field(0x08, p, "Name"))
            out.append((seq, nm))
        out.sort()
        return [n for _s, n in out]

    # ---------- dump ----------
    FACC = {1:"private",2:"private protected",3:"internal",4:"protected",5:"protected internal",6:"public"}
    MACC = {1:"private",2:"private protected",3:"internal",4:"protected",5:"protected internal",6:"public"}
    # TypeAttributes 的可见性掩码含义和 FieldAccess 完全不同，不能复用 FACC：
    #   0=NotPublic(顶层 internal) 1=Public 2=NestedPublic 3=NestedPrivate
    #   4=NestedFamily 5=NestedAssembly 6=NestedFamANDAssem 7=NestedFamORAssem
    TACC = {0:"internal(top)",1:"public",2:"nested public",3:"nested private",
            4:"nested protected",5:"nested internal",6:"nested private protected",
            7:"nested protected internal"}

    def fflags(self, v):
        return "%s%s%s" % (self.FACC.get(v & 7, "?"),
                           " static" if v & 0x10 else "",
                           " readonly" if v & 0x20 else (" const" if v & 0x40 else ""))

    def mflags(self, v):
        return "%s%s%s" % (self.MACC.get(v & 7, "?"),
                           " static" if v & 0x10 else "",
                           " abstract" if v & 0x400 else (" virtual" if v & 0x40 else ""))

    def dump_type(self, fullname):
        rids = self.find_typedef(fullname)
        if not rids:
            print(f"!! 未找到类型 {fullname}")
            return
        for rid in rids:
            nfields = self.rows.get(0x04, 0)
            nmethods = self.rows.get(0x06, 0)
            fstart = self.cell(0x02, rid, 4)   # FieldList
            mstart = self.cell(0x02, rid, 5)   # MethodList
            ntd = self.rows.get(0x02, 0)
            fend = self.cell(0x02, rid + 1, 4) if rid < ntd else nfields + 1
            mend = self.cell(0x02, rid + 1, 5) if rid < ntd else nmethods + 1
            flags = self.cell(0x02, rid, 0)
            ext = self.cell(0x02, rid, 3)
            base = self._coded_decode("TypeDefOrRef", ext) if ext else "-"
            vis = self.TACC.get(flags & 7, "?")
            kind = "interface" if flags & 0x20 else (
                   "static class" if (flags & 0x80 and flags & 0x100) else
                   "abstract class" if flags & 0x80 else
                   "sealed class" if flags & 0x100 else "class")
            print(f"\n######## {fullname}  (TypeDef rid={rid}, {vis} {kind}, flags=0x{flags:X}, base={base}) ########")
            print("  --- 字段 ---")
            for f in range(fstart, fend):
                if f == 0: continue
                fname = self.str_at(self.field(0x04, f, "Name"))
                ff = self.field(0x04, f, "Flags")
                fsig = self.field(0x04, f, "Signature")
                try: ftype = self.field_sig(fsig)
                except Exception as e: ftype = f"<err {e}>"
                print(f"    [{self.fflags(ff)}] {ftype} {fname}")
            print("  --- 方法 ---")
            for m in range(mstart, mend):
                if m == 0: continue
                mname = self.str_at(self.field(0x06, m, "Name"))
                msig = self.field(0x06, m, "Signature")
                mf = self.field(0x06, m, "Flags")
                try:
                    ret, params = self.method_sig(msig)
                    pn = self.param_names(m)
                    if len(pn) == len(params):
                        ps = ", ".join("%s %s" % (t, n) for t, n in zip(params, pn))
                    else:
                        ps = ", ".join(params)
                    print(f"    [{self.mflags(mf)}] {ret} {mname}({ps})")
                except Exception as e:
                    print(f"    [{self.mflags(mf)}] <sig err {e}> {mname}")

    def grep_types(self, needle):
        hits = []
        for rid in range(1, self.rows.get(0x02, 0) + 1):
            n = self.typedef_name(rid)
            if needle.lower() in n.lower():
                hits.append(n)
        return sorted(set(hits))

    def grep_members(self, needle):
        out = []
        for m in range(1, self.rows.get(0x06, 0) + 1):
            n = self.str_at(self.field(0x06, m, "Name"))
            if needle.lower() in n.lower():
                out.append(n)
        return sorted(set(out))


if __name__ == "__main__":
    path = sys.argv[1]
    md = MD(path)
    mode = sys.argv[2] if len(sys.argv) > 2 else "dump"
    if mode == "dump":
        for t in sys.argv[3:]:
            md.dump_type(t)
    elif mode == "grep":
        for n in sys.argv[3:]:
            print(f"=== 类型匹配 '{n}' ===")
            for t in md.grep_types(n): print("   ", t)
            print(f"=== 成员匹配 '{n}' ===")
            for t in md.grep_members(n)[:60]: print("   ", t)
