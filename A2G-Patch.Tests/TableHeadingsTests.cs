using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace A2GPatch.Tests
{
    /// <summary>Tests for TableHeadings: both functions rewritten in their own bytes, the table taken from the original, and refusing what it doesn't know.</summary>
    public class TableHeadingsTests
    {
        private static readonly TableHeadings Headings = Patch.Get<TableHeadings>();

        // The original exe's import entries of GetObjectA, GetBitmapBits and SetBitmapBits, then operator new
        // and delete in the test exe's code section (at its start).
        private static readonly uint[] Table = { 0x677070, 0x6770B0, 0x6770FC, 0x402000, 0x402010 };

        // The functions behind 300 bytes of filler in the code section (file 0x400, loaded at 0x402000).
        private const int At = (int)TestExe.CodeAt + 300;
        private const uint Va = TestExe.Base + TestExe.CodeRva + 300;

        private static byte[] Exe(byte[] functions) => TestExe.Build(i => GameCode.Exe(functions));

        private static byte[] Apply(byte[] image, Site[] sites)
        {
            byte[] result = (byte[])image.Clone();
            foreach (Site site in sites)
                site.Patched.CopyTo(result, site.Offset);
            return result;
        }

        [Fact]
        public void Find_RewritesBothFunctions_AndFindsThemPatched()
        {
            byte[] image = Exe(TableHeadings.OriginalBytes(Va, Table));
            Site[] sites = Headings.Find(image);

            Site site = Assert.Single(sites);
            Assert.Equal(At, site.Offset);
            Assert.False(site.IsPatched);
            Assert.Equal(image.Skip(At).Take(TableHeadings.Size), site.Original);
            Assert.Equal(TableHeadings.PatchedBytes(Va, Table), site.Patched);

            Site again = Assert.Single(Headings.Find(Apply(image, sites)));
            Assert.True(again.IsPatched);
            Assert.Equal(site.Original, again.Original);
            Assert.Equal(site.Patched, again.Patched);
        }

        [Fact]
        public void OriginalBytes_UseTheImportsAndCallNewAndDelete()
        {
            byte[] code = TableHeadings.OriginalBytes(0x5EB270, Table);

            Assert.Equal(TableHeadings.Size, code.Length);
            Assert.Equal("8B3570706700".Hex(), code.Skip(0x0A).Take(6));            // mov esi,[GetObjectA]
            Assert.Equal("FF15B0706700".Hex(), code.Skip(0x89).Take(6));            // call [GetBitmapBits]
            Assert.Equal("FF15FC706700".Hex(), code.Skip(0x10E).Take(6));           // call [SetBitmapBits]
            Assert.All(TableHeadings.Calls[0], at => Assert.Equal(0x402000L, 0x5EB270 + Patch.Target(code, at)));   // operator new
            Assert.All(TableHeadings.Calls[1], at => Assert.Equal(0x402010L, 0x5EB270 + Patch.Target(code, at)));   // operator delete
        }

        [Fact]
        public void PatchedBytes_EnterAtBothPlaces_AndReachTheGameThroughTheTable()
        {
            byte[] code = TableHeadings.PatchedBytes(0x5EB270, Table);

            Assert.Equal(TableHeadings.Size, code.Length);
            Assert.Equal("31C055".Hex(), code.Take(3));                                    // left: xor eax,eax / push ebp
            Assert.Equal("31C040E9".Hex(), code.Skip(TableHeadings.Right).Take(4));       // right: xor eax,eax / inc eax / jmp
            Assert.Equal(2L, Patch.Target(code, TableHeadings.Right + 3));               // into left's code, behind its xor
            Assert.Equal(Table, Enumerable.Range(0, 5).Select(i => BitConverter.ToUInt32(code, TableHeadings.Table + 4 * i)));
            uint table = 0x5EB270 + TableHeadings.Table;
            Assert.All(TableHeadings.Absolute, at => Assert.InRange(BitConverter.ToUInt32(code, at), table, table + 16));
            Assert.All(code.Skip(TableHeadings.Code.Length), b => Assert.Equal(TableHeadings.Fill, b));
            Assert.Equal(code.Length, TableHeadings.PatchedCode.Length);
        }

        public static IEnumerable<object[]> UnknownCode()
        {
            byte[] original = TableHeadings.OriginalBytes(Va, Table);
            byte[] exe = Exe(original);
            byte[] patched = Apply(exe, Headings.Find(exe));
            uint[] outside = { Table[0], Table[1], Table[2], 0x900000, Table[4] };
            return new[]
            {
                GameCode.Exe(original),                                                            // no exe headers
                TestExe.Build(i => GameCode.Exe(original, TableHeadings.OriginalBytes(Va + 0x280 + 16, Table))), // twice
                exe.With(At + 0x153, 0x12345678),                                                  // GetObjectA's second use elsewhere
                Exe(TableHeadings.OriginalBytes(Va, outside)),                                     // operator new outside the exe
                patched.With(At + TableHeadings.Table + 12, 0x900000),                             // the table's new outside the exe
                patched.With(At + TableHeadings.Absolute[0], 0x12345678),                          // a table elsewhere
                TestExe.Build(i => new byte[600], overlay: original),                              // outside the sections
            }.Select(image => new object[] { image });
        }

        [Theory]
        [MemberData(nameof(UnknownCode))]
        public void Find_InUnknownCode_FindsNothing(byte[] image)
        {
            Assert.Null(Headings.Find(image));
        }
    }
}
