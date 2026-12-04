using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace PPDMultiServerService
{
    class ServiceRoomInfo
    {
        public int Port
        {
            get;
            private set;
        }

        public bool RegisterToPPD
        {
            get;
            private set;
        }

        public string UserName
        {
            get;
            private set;
        }

        public string Password
        {
            get;
            private set;
        }

        public string RoomName
        {
            get;
            private set;
        }

        public string[] AllowedModIds
        {
            get;
            private set;
        }

        /// <summary>
        /// 部屋情報の XML に書かれた、ログを保存するフォルダーを返します（書かれていなければ空）。
        /// </summary>
        /// <exception cref="InvalidDataException">XML として読めないか、Rooms 要素が無いとき。</exception>
        public static string ParseLogDir(string filePath)
        {
            var rooms = LoadRooms(filePath);
            return rooms.Element("LogDir")?.Value.Trim() ?? "";
        }

        /// <summary>
        /// 部屋情報の XML から部屋の一覧を読みます。
        /// 1 つでも間違った部屋があれば、どの部屋も返さずに例外を投げます（一部の部屋だけ動くことのないように）。
        /// </summary>
        /// <exception cref="InvalidDataException">XML の内容が間違っているとき。メッセージにファイルと部屋の番号が入ります。</exception>
        public static ServiceRoomInfo[] Parse(string filePath)
        {
            var roomElements = LoadRooms(filePath).Elements("Room").ToArray();
            if (roomElements.Length == 0)
            {
                throw Error(filePath, "no <Room> is defined.");
            }

            var ret = new List<ServiceRoomInfo>();
            var usedPorts = new Dictionary<int, int>();
            for (int i = 0; i < roomElements.Length; i++)
            {
                var room = roomElements[i];
                var roomNumber = i + 1;

                var portText = Required(filePath, roomNumber, room, "Port");
                if (!int.TryParse(portText, out int port) || port < 1 || port > 65535)
                {
                    throw Error(filePath, $"Room #{roomNumber}: Port '{portText}' is not a valid port number (1-65535).");
                }
                if (usedPorts.TryGetValue(port, out int otherRoomNumber))
                {
                    throw Error(filePath, $"Room #{roomNumber}: Port {port} is already used by Room #{otherRoomNumber}.");
                }
                usedPorts.Add(port, roomNumber);

                var registerText = Required(filePath, roomNumber, room, "RegisterToPPD");
                if (!bool.TryParse(registerText, out bool registerToPPD))
                {
                    throw Error(filePath, $"Room #{roomNumber}: RegisterToPPD '{registerText}' must be True or False.");
                }

                ret.Add(new ServiceRoomInfo
                {
                    Port = port,
                    RegisterToPPD = registerToPPD,
                    UserName = room.Element("UserName")?.Value ?? "",
                    Password = room.Element("Password")?.Value ?? "",
                    RoomName = room.Element("RoomName")?.Value ?? "",
                    AllowedModIds = [.. (room.Element("AllowedMods")?.Elements("Mod") ?? []).Select(mod =>
                        mod.Element("ID")?.Value.Trim() ?? ""
                    ).Where(id => !String.IsNullOrEmpty(id))],
                });
            }
            return [.. ret];
        }

        static XElement LoadRooms(string filePath)
        {
            XDocument doc;
            try
            {
                doc = XDocument.Load(filePath);
            }
            catch (XmlException e)
            {
                throw Error(filePath, $"not a valid XML ({e.Message})", e);
            }
            return doc.Element("Rooms") ?? throw Error(filePath, "the root element must be <Rooms>.");
        }

        static string Required(string filePath, int roomNumber, XElement room, string name)
        {
            var element = room.Element(name) ?? throw Error(filePath, $"Room #{roomNumber}: <{name}> is missing.");
            return element.Value.Trim();
        }

        static InvalidDataException Error(string filePath, string message, Exception inner = null)
        {
            return new InvalidDataException($"Invalid room info {filePath}: {message}", inner);
        }
    }
}
