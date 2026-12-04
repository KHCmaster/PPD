using PPDMultiServerService;
using System;
using System.IO;
using Xunit;

namespace UnitTests.Libraries
{
    /// <summary>
    /// PPDMultiServerService の部屋情報の XML（MultiRoomInfo.xml）を読むところのテストです。
    /// 間違った XML では、どこが間違っているかが分かるメッセージの InvalidDataException になることを確かめます。
    /// </summary>
    public sealed class ServiceRoomInfoTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "ServiceRoomInfoTests_" + Guid.NewGuid().ToString("N"));

        public ServiceRoomInfoTests()
        {
            Directory.CreateDirectory(dir);
        }

        public void Dispose()
        {
            Directory.Delete(dir, true);
        }

        string Write(string xml)
        {
            var path = Path.Combine(dir, "MultiRoomInfo.xml");
            File.WriteAllText(path, xml);
            return path;
        }

        static string Room(string port = "54321", string register = "False", string extra = "") =>
            $"<Room><Port>{port}</Port><RegisterToPPD>{register}</RegisterToPPD>{extra}</Room>";

        [Fact]
        public void Parse_ReadsRooms()
        {
            var path = Write($@"<Rooms><LogDir> C:\PPDLog </LogDir>
                <Room><Port>54321</Port><RegisterToPPD>True</RegisterToPPD><UserName>u</UserName><Password>p</Password><RoomName>r</RoomName>
                  <AllowedMods><Mod><ID></ID></Mod><Mod><ID> mod1 </ID></Mod></AllowedMods></Room>
                {Room("54322", "false")}</Rooms>");

            var rooms = ServiceRoomInfo.Parse(path);

            Assert.Equal(@"C:\PPDLog", ServiceRoomInfo.ParseLogDir(path));
            Assert.Equal(2, rooms.Length);
            Assert.Equal(54321, rooms[0].Port);
            Assert.True(rooms[0].RegisterToPPD);
            Assert.Equal(("u", "p", "r"), (rooms[0].UserName, rooms[0].Password, rooms[0].RoomName));
            Assert.Equal("mod1", Assert.Single(rooms[0].AllowedModIds));
            // 書かなくてもよい要素は空になる
            Assert.False(rooms[1].RegisterToPPD);
            Assert.Equal(("", "", ""), (rooms[1].UserName, rooms[1].Password, rooms[1].RoomName));
            Assert.Empty(rooms[1].AllowedModIds);
        }

        [Fact]
        public void ParseLogDir_IsEmptyWhenNotWritten()
        {
            Assert.Equal("", ServiceRoomInfo.ParseLogDir(Write($"<Rooms>{Room()}</Rooms>")));
        }

        [Theory]
        [InlineData("<Rooms><Room>", "not a valid XML")]
        [InlineData("<Room><Port>1</Port></Room>", "root element must be <Rooms>")]
        [InlineData("<Rooms></Rooms>", "no <Room> is defined")]
        [InlineData("<Rooms><Room><RegisterToPPD>False</RegisterToPPD></Room></Rooms>", "Room #1: <Port> is missing")]
        [InlineData("<Rooms><Room><Port>abc</Port><RegisterToPPD>False</RegisterToPPD></Room></Rooms>", "Room #1: Port 'abc' is not a valid port number")]
        [InlineData("<Rooms><Room><Port>0</Port><RegisterToPPD>False</RegisterToPPD></Room></Rooms>", "Port '0' is not a valid port number")]
        [InlineData("<Rooms><Room><Port>65536</Port><RegisterToPPD>False</RegisterToPPD></Room></Rooms>", "Port '65536' is not a valid port number")]
        [InlineData("<Rooms><Room><Port>1</Port></Room></Rooms>", "Room #1: <RegisterToPPD> is missing")]
        [InlineData("<Rooms><Room><Port>1</Port><RegisterToPPD>Yes</RegisterToPPD></Room></Rooms>", "RegisterToPPD 'Yes' must be True or False")]
        [InlineData("<Rooms><Room><Port>1</Port><RegisterToPPD>False</RegisterToPPD></Room><Room><Port>1</Port><RegisterToPPD>False</RegisterToPPD></Room></Rooms>",
            "Room #2: Port 1 is already used by Room #1")]
        public void Parse_ThrowsWithMessageForInvalidXml(string xml, string expected)
        {
            var path = Write(xml);

            var e = Assert.Throws<InvalidDataException>(() => ServiceRoomInfo.Parse(path));

            Assert.Contains(path, e.Message);
            Assert.Contains(expected, e.Message);
        }

        [Fact]
        public void ParseLogDir_ThrowsForBrokenXml()
        {
            var path = Write("<Rooms><LogDir>");

            Assert.Throws<InvalidDataException>(() => ServiceRoomInfo.ParseLogDir(path));
        }
    }
}
