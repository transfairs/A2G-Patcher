using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace A2GPatch.Tests
{
    /// <summary>Tests for TableSlide: the code in the unused function, the frame, the setup and the post pointed at it, and refusing what it doesn't know.</summary>
    public class TableSlideTests
    {
        private static readonly TableSlide Slide = Patch.Get<TableSlide>();

        // Where the pieces lie in the test exe's code section (loaded at 0x402000), and the functions they call.
        private const int Paint = 0x000, Rows = 0x100, Thread = 0x200, EndThread = 0x300, Setup = 0x400, Ftol = 0x500, Begin = 0x540, Unused = 0x600;
        private const int Select = 0xF00, Fill = 0xF10, Cells = 0xF20, Row = 0xF30, Other = 0xF40, Size = 0x1000;
        private const int Frame = EndThread + TableSlide.FrameAt, Draw = Frame + 0x10;
        private const uint Va = TestExe.Base + TestExe.CodeRva;
        private static readonly byte[] Message = { 0x98, 0xED, 0xC1, 0x00 };

        private static readonly string[][] Imports =
        {
            new[] { "WINMM.dll", "timeGetTime" },
            new[] { "USER32.dll", "CopyRect", "PostMessageA" },
            new[] { "GDI32.dll", "BitBlt" },
            new[] { "KERNEL32.dll", "Sleep" },
        };

        // The pattern's bytes, its wildcards 0.
        private static byte[] Bytes(byte?[] pattern) => pattern.Select(b => b ?? 0).ToArray();

        private static void Call(byte[] code, int at, int target) => BitConverter.GetBytes(target - (at + 5)).CopyTo(code, at + 1);

        // The code section with the places as the game has them; the unused function holds int3 between its start and end.
        internal static byte[] Code(Func<byte[], byte[]> change = null)
        {
            byte[] code = Enumerable.Repeat((byte)0xCC, Size).ToArray();
            Bytes(TableSlide.Paint).CopyTo(code, Paint);
            Call(code, Paint + TableSlide.PaintSelectCall, Select);
            Bytes(TableSlide.Rows).CopyTo(code, Rows);
            Call(code, Rows + TableSlide.FillCall, Fill);
            Call(code, Rows + TableSlide.CellsCall, Cells);
            Call(code, Rows + TableSlide.RowCall, Row);
            Bytes(TableSlide.ThreadOriginal).CopyTo(code, Thread);
            Message.CopyTo(code, Thread + TableSlide.PostAt + 1);
            Call(code, Thread + 0x90, Other);                                   // the handler's other call
            Call(code, Thread + TableSlide.ThreadFrameCall, Frame);
            Bytes(TableSlide.FrameOriginal).CopyTo(code, EndThread);
            Bytes(TableSlide.SetupOriginal).CopyTo(code, Setup);
            Call(code, Setup + 2, Draw);
            Bytes(TableSlide.Ftol).CopyTo(code, Ftol);
            Bytes(TableSlide.BeginThread).CopyTo(code, Begin);
            Bytes(TableSlide.UnusedHead).CopyTo(code, Unused);
            Bytes(TableSlide.UnusedTail).CopyTo(code, Unused + TableSlide.UnusedSize - 0x10);
            return change == null ? code : change(code);
        }

        private static byte[] Exe(Func<byte[], byte[]> change = null) => TestExe.Build(i => Code(change), imports: Imports);

        private static byte[] Apply(byte[] image, Site[] sites)
        {
            byte[] result = (byte[])image.Clone();
            foreach (Site site in sites)
                site.Patched.CopyTo(result, site.Offset);
            return result;
        }

        private static byte[] Take(byte[] image, Site[] sites)
        {
            byte[] result = (byte[])image.Clone();
            foreach (Site site in sites)
                site.Original.CopyTo(result, site.Offset);
            return result;
        }

        // The exe's import entries and functions in the table's order.
        private static uint[] Table(byte[] image)
        {
            PeFile pe = PeFile.Read(image);
            return TableSlide.Imports.Select(name => pe.Imports[name])
                .Concat(new[] { Select, Fill, Cells, Row, Paint, Ftol, EndThread, Begin, Thread, Setup + 7 }.Select(at => Va + (uint)at)).ToArray();
        }

        [Fact]
        public void Find_PointsTheFrameTheSetupAndThePostAtTheCode_AndTakesItBack()
        {
            byte[] image = Exe();
            Dictionary<uint, byte[]> originals = new Dictionary<uint, byte[]> { { PeFile.Read(image).Imports["timeGetTime"], image.Skip((int)TestExe.CodeAt + Unused).Take(TableSlide.UnusedSize).ToArray() } };
            Site[] sites = TableSlide.Find(image, originals);

            Assert.Equal(new long[] { Unused, Frame, Setup, Thread + TableSlide.PostAt }.Select(at => TestExe.CodeAt + at), sites.Select(s => s.Offset));
            Assert.All(sites, s => Assert.False(s.IsPatched));
            Assert.Equal(TableSlide.PatchedBytes(Va + Unused, Table(image)), sites[0].Patched);
            Assert.Equal("E9", sites[1].Patched[0].ToString("X2"));
            Assert.Equal(TestExe.CodeAt + Unused, Patch.Target(Apply(image, sites), sites[1].Offset));                  // frame -> code+0
            Assert.Equal(TestExe.CodeAt + Unused + TableSlide.Start, Patch.Target(Apply(image, sites), sites[2].Offset)); // setup -> start
            Assert.Equal(new byte[] { 0x90, 0x90 }, sites[2].Patched.Skip(5));
            Assert.Equal(TableSlide.Post(true, Message), sites[3].Patched);
            Assert.Equal(0xF0, sites[3].Patched[5]);                                                                      // lock inc

            byte[] patched = Apply(image, sites);
            Site[] again = TableSlide.Find(patched, originals);
            Assert.All(again, s => Assert.True(s.IsPatched));
            Assert.True(Slide.IsApplied(again));
            Assert.Equal(sites.Select(s => s.Patched), again.Select(s => s.Patched));
            Assert.Equal(image, Take(patched, again));
            // without the unused function's original bytes the patched exe can't be taken back
            Assert.Null(TableSlide.Find(patched, new Dictionary<uint, byte[]>()));
        }

        [Fact]
        public void PatchedBytes_HoldTheCodeAtItsAddress_AndTheTable()
        {
            uint[] table = Enumerable.Range(1, 14).Select(i => (uint)(0x1000 * i)).ToArray();
            byte[] code = TableSlide.PatchedBytes(0x60D000, table);

            Assert.Equal(TableSlide.UnusedSize, code.Length);
            Assert.Equal(table, Enumerable.Range(0, 14).Select(i => BitConverter.ToUInt32(code, TableSlide.Table + 4 * i)));
            Assert.All(TableSlide.Absolute, at => Assert.InRange(BitConverter.ToUInt32(code, at), 0x60D000u + TableSlide.Table, 0x60D000u + TableSlide.Table + 4 * 13));
            Assert.All(code.Skip(TableSlide.Code.Length), b => Assert.Equal(TableSlide.Fill, b));
            Assert.Equal(0xC3, code[TableSlide.Start - 1]);                                    // start follows the code's last ret
        }

        [Fact]
        public void Originals_AreTheUnusedFunctionOfEachBuild()
        {
            Assert.Equal(new uint[] { 0x67765C, 0xCBAE18, 0x67C65C }, TableSlide.Originals.Keys);
            foreach (byte[] original in TableSlide.Originals.Values)
            {
                Assert.Equal(TableSlide.UnusedSize, original.Length);
                Assert.Single(Patch.FindAll(original, TableSlide.UnusedHead));
                Assert.Equal(TableSlide.UnusedSize - 0x10, Assert.Single(Patch.FindAll(original, TableSlide.UnusedTail.Take(16).ToArray())));
            }
        }

        public static IEnumerable<object[]> UnknownCode()
        {
            byte[] image = Exe();
            Dictionary<uint, byte[]> originals = new Dictionary<uint, byte[]> { { PeFile.Read(image).Imports["timeGetTime"], image.Skip((int)TestExe.CodeAt + Unused).Take(TableSlide.UnusedSize).ToArray() } };
            byte[] patched = Apply(image, TableSlide.Find(image, originals));
            int at = (int)TestExe.CodeAt;
            return new[]
            {
                Code(),                                                                                    // no exe headers
                TestExe.Build(i => Code(), imports: Imports.Take(3).ToArray()),                            // no Sleep
                Exe(c => { Call(c, Thread + TableSlide.ThreadFrameCall, Other); return c; }),              // the handler calls elsewhere
                Exe(c => { Call(c, Setup + 2, Other); return c; }),                                        // the setup draws elsewhere
                Exe(c => { c[Unused] = 0x90; return c; }),                                                 // no unused function
                Exe(c => { c[Unused + 0x100] = 0x83; Bytes(TableSlide.UnusedTail).CopyTo(c, Unused + 0x100); return c; }), // the function ends early
                Exe(c => c.Concat(Bytes(TableSlide.Ftol)).ToArray()),                                      // _ftol twice
                patched.With(at + Frame + 1, 0x100),                                                       // the frame jumps elsewhere
                patched.With(at + Unused + TableSlide.Table, 0x12345678),                                  // a table that isn't the exe's
                Apply(image, TableSlide.Find(image, originals).Take(3).ToArray()),                         // the post left as it was
            }.Select(i => new object[] { i, originals });
        }

        [Theory]
        [MemberData(nameof(UnknownCode))]
        public void Find_InUnknownCode_FindsNothing(byte[] image, Dictionary<uint, byte[]> originals)
        {
            Assert.Null(TableSlide.Find(image, originals));
        }
    }
}
