using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Magic.Platform
{
    public sealed class Import
    {
        public string dll { get; set; }
        public string symbol { get; set; }
        public bool by_ordinal { get; set; }
        public int? ordinal { get; set; }
        public bool delay_import { get; set; }
        public bool is_api_set { get; set; }
        public string api_set_contract { get; set; }
        public int[] api_set_version { get; set; }
    }

    public sealed class Export
    {
        public string name { get; set; }
        public uint ordinal { get; set; }
        public string forwarder { get; set; }
    }

    public sealed class PeInfo
    {
        public string path { get; set; }
        public string architecture { get; set; }
        public ushort machine { get; set; }
        public List<Import> imports { get; set; } = new List<Import>();
        public List<Export> exports { get; set; } = new List<Export>();
    }

    // Read file bytes only; never load or execute the inspected binary.
    public sealed class PeReader
    {
        readonly byte[] bytes;
        readonly List<Section> sections = new List<Section>();
        readonly long directory;
        readonly uint directoryCount;
        readonly uint headerSize;
        readonly ulong imageBase;
        readonly bool pe64;
        readonly PeInfo result;
        struct Section { public uint rva, size, raw, rawSize; }

        PeReader(string path)
        {
            bytes = File.ReadAllBytes(path);
            if (U16(0) != 0x5a4d) throw Bad("missing MZ signature");
            long pe = U32(0x3c);
            if (U32(pe) != 0x4550) throw Bad("missing PE signature");
            ushort machine = U16(pe + 4), count = U16(pe + 6), optionalSize = U16(pe + 20);
            long optional = pe + 24;
            Check(optional, optionalSize);
            ushort magic = U16(optional);
            if (magic != 0x10b && magic != 0x20b) throw Bad("unsupported optional header");
            pe64 = magic == 0x20b;
            int prefix = pe64 ? 112 : 96;
            if (optionalSize < prefix) throw Bad("truncated optional header");
            imageBase = pe64 ? U64(optional + 24) : U32(optional + 28);
            headerSize = U32(optional + 60);
            directoryCount = U32(optional + prefix - 4);
            if (directoryCount > (optionalSize - prefix) / 8) throw Bad("truncated data directories");
            directory = optional + prefix;
            long table = optional + optionalSize;
            Check(table, count * 40L);
            for (int i = 0; i < count; i++)
            {
                long s = table + i * 40;
                sections.Add(new Section { size = U32(s + 8), rva = U32(s + 12), rawSize = U32(s + 16), raw = U32(s + 20) });
            }
            result = new PeInfo { path = Path.GetFullPath(path), machine = machine,
                architecture = machine == 0x8664 ? "x64" : machine == 0x14c ? "x86" : machine == 0xaa64 ? "arm64" : "machine-" + machine.ToString("x4") };
        }

        static InvalidDataException Bad(string message) { return new InvalidDataException("Invalid PE: " + message); }
        void Check(long offset, long size)
        {
            if (offset < 0 || size < 0 || offset > bytes.LongLength - size) throw Bad("file offset out of bounds");
        }
        ushort U16(long p) { Check(p, 2); return BitConverter.ToUInt16(bytes, checked((int)p)); }
        uint U32(long p) { Check(p, 4); return BitConverter.ToUInt32(bytes, checked((int)p)); }
        ulong U64(long p) { Check(p, 8); return BitConverter.ToUInt64(bytes, checked((int)p)); }
        long Offset(uint rva, int length)
        {
            if (rva < headerSize && (ulong)rva + (uint)length <= headerSize) { Check(rva, length); return rva; }
            foreach (Section s in sections)
            {
                if (rva < s.rva || (ulong)rva - s.rva >= Math.Max(s.size, s.rawSize)) continue;
                ulong delta = (ulong)rva - s.rva;
                if (delta + (uint)length > s.rawSize) throw Bad("RVA points outside section file data");
                long p = checked((long)((ulong)s.raw + delta));
                Check(p, length); return p;
            }
            throw Bad("unmapped RVA " + rva.ToString("x"));
        }
        uint Add(uint rva, uint amount) { return checked(rva + amount); }
        string Text(uint rva)
        {
            var text = new StringBuilder();
            for (uint i = 0; i < 65536; i++)
            {
                byte b = bytes[Offset(Add(rva, i), 1)];
                if (b == 0) return text.ToString();
                text.Append((char)b);
            }
            throw Bad("unterminated name");
        }
        bool Directory(int index, out uint rva, out uint size)
        {
            rva = size = 0;
            if (index >= directoryCount) return false;
            rva = U32(directory + index * 8); size = U32(directory + index * 8 + 4);
            if ((rva == 0) != (size == 0)) throw Bad("incomplete directory");
            return rva != 0;
        }
        uint Address(ulong address, bool rva)
        {
            if (!rva)
            {
                if (address < imageBase) throw Bad("delay import VA below image base");
                address -= imageBase;
            }
            return checked((uint)address);
        }
        void Thunks(string dll, uint table, bool delayed, bool rva)
        {
            if (table == 0) throw Bad("missing import lookup table");
            int step = pe64 ? 8 : 4;
            ulong flag = pe64 ? 0x8000000000000000UL : 0x80000000UL;
            Match contract = Regex.Match(dll, @"^(?:api|ext)-ms-win-.+-l(\d+)-(\d+)-(\d+)(?:\.dll)?$", RegexOptions.IgnoreCase);
            for (uint i = 0; ; i = checked(i + (uint)step))
            {
                long p = Offset(Add(table, i), step);
                ulong value = pe64 ? U64(p) : U32(p);
                if (value == 0) return;
                bool ordinal = (value & flag) != 0;
                result.imports.Add(new Import {
                    dll = dll, symbol = ordinal ? null : Text(Add(Address(value, rva), 2)),
                    by_ordinal = ordinal, ordinal = ordinal ? (int?)(value & 0xffff) : null, delay_import = delayed,
                    is_api_set = contract.Success, api_set_contract = contract.Success ? Regex.Replace(dll, @"\.dll$", "", RegexOptions.IgnoreCase) : null,
                    api_set_version = contract.Success ? new[] { int.Parse(contract.Groups[1].Value), int.Parse(contract.Groups[2].Value), int.Parse(contract.Groups[3].Value) } : null
                });
            }
        }
        void Imports(bool delayed)
        {
            uint rva, size;
            if (!Directory(delayed ? 13 : 1, out rva, out size)) return;
            int stride = delayed ? 32 : 20;
            for (uint i = 0; (ulong)i + (uint)stride <= size; i = checked(i + (uint)stride))
            {
                long p = Offset(Add(rva, i), stride);
                bool zero = true;
                for (int j = 0; j < stride; j += 4) if (U32(p + j) != 0) zero = false;
                if (zero) return;
                if (delayed)
                {
                    uint attributes = U32(p);
                    if ((attributes & ~1U) != 0) throw Bad("unknown delay import attributes");
                    bool isRva = (attributes & 1) != 0;
                    uint name = Address(U32(p + 4), isRva);
                    uint lookup = U32(p + 16);
                    if (lookup == 0) lookup = U32(p + 12);
                    Thunks(Text(name), Address(lookup, isRva), true, isRva);
                }
                else
                {
                    uint lookup = U32(p);
                    if (lookup == 0 && U32(p + 4) != 0) throw Bad("bound imports without original lookup table");
                    Thunks(Text(U32(p + 12)), lookup == 0 ? U32(p + 16) : lookup, false, true);
                }
            }
            throw Bad("unterminated import descriptors");
        }
        void Exports()
        {
            uint rva, size;
            if (!Directory(0, out rva, out size)) return;
            if (size < 40) throw Bad("truncated export directory");
            long p = Offset(rva, 40);
            uint ordinalBase = U32(p + 16), functions = U32(p + 20), names = U32(p + 24);
            uint addresses = U32(p + 28), nameTable = U32(p + 32), ordinals = U32(p + 36);
            var byIndex = new Dictionary<uint, List<string>>();
            for (uint i = 0; i < names; i++)
            {
                uint index = U16(Offset(Add(ordinals, checked(i * 2)), 2));
                if (index >= functions) throw Bad("export ordinal outside address table");
                if (!byIndex.ContainsKey(index)) byIndex[index] = new List<string>();
                byIndex[index].Add(Text(U32(Offset(Add(nameTable, checked(i * 4)), 4))));
            }
            for (uint i = 0; i < functions; i++)
            {
                uint address = U32(Offset(Add(addresses, checked(i * 4)), 4));
                if (address == 0) continue;
                string forwarder = address >= rva && (ulong)address < (ulong)rva + size ? Text(address) : null;
                List<string> aliases;
                if (!byIndex.TryGetValue(i, out aliases)) aliases = new List<string> { null };
                foreach (string name in aliases) result.exports.Add(new Export { name = name, ordinal = checked(ordinalBase + i), forwarder = forwarder });
            }
        }
        public static PeInfo Read(string path)
        {
            var reader = new PeReader(path);
            reader.Imports(false); reader.Imports(true); reader.Exports();
            return reader.result;
        }
    }
}
