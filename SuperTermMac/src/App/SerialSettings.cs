using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SuperTerm
{
    [DataContract]
    internal sealed class SerialSettings
    {
        [DataMember] public int Baud = 115200;
        [DataMember] public int DataBits = 8;
        [DataMember] public Parity Parity = Parity.None;
        [DataMember] public StopBits StopBits = StopBits.One;
        [DataMember] public Handshake Flow = Handshake.None;
        [DataMember] public bool Dtr;
        [DataMember] public bool Rts;
        [DataMember] public bool Echo;
        [DataMember] public bool EnableIme = true;
        [DataMember] public string EncodingName = "UTF-8";
        [DataMember] public string Enter = "CR";
        [DataMember(EmitDefaultValue = false)] public SerialSizeMode SizeMode;

        public static bool ValidEncoding(string name)
        {
            return name == "UTF-8" || name == "GB18030" || name == "ASCII";
        }

        public Encoding Encoding
        {
            get
            {
                if (EncodingName == "ASCII")
                    return Encoding.GetEncoding(20127, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
                return Encoding.GetEncoding(EncodingName == "GB18030" ? 54936 : 65001);
            }
        }

        public string NewLine
        {
            get { return Enter == "CRLF" ? "\r\n" : Enter == "LF" ? "\n" : "\r"; }
        }

        public string Summary
        {
            get
            {
                string stop = StopBits == StopBits.OnePointFive ? "1.5" : StopBits == StopBits.Two ? "2" : "1";
                return DataBits.ToString(CultureInfo.InvariantCulture) + Parity.ToString()[0] + stop + "  ·  " + EncodingName;
            }
        }

        public SerialSettings Copy()
        {
            return (SerialSettings)MemberwiseClone();
        }

        public static string ProfilePath
        {
            get { return Path.Combine(ProfileStore.DataDirectory, "serial.txt"); }
        }

        public static SerialSettings Load(out string port)
        {
            port = null;
            var settings = new SerialSettings();
            try
            {
                string[] values = File.ReadAllLines(ProfilePath);
                if (values.Length != 11 && values.Length != 12)
                    return settings;

                int baud, bits;
                Parity parity;
                StopBits stop;
                Handshake flow;
                if (Int32.TryParse(values[1], out baud) && baud > 0 && baud <= 4000000)
                    settings.Baud = baud;
                if (Int32.TryParse(values[2], out bits) && bits >= 5 && bits <= 8)
                    settings.DataBits = bits;
                if (Enum.TryParse(values[3], out parity) && Enum.IsDefined(typeof(Parity), parity))
                    settings.Parity = parity;
                if (Enum.TryParse(values[4], out stop) && Enum.IsDefined(typeof(StopBits), stop) && stop != StopBits.None)
                    settings.StopBits = stop;
                if (Enum.TryParse(values[5], out flow) && Enum.IsDefined(typeof(Handshake), flow))
                    settings.Flow = flow;
                settings.Dtr = values[6] == "1";
                settings.Rts = values[7] == "1";
                settings.Echo = values[8] == "1";
                settings.EncodingName = ValidEncoding(values[9]) ? values[9] : "UTF-8";
                if (values[10] == "LF" || values[10] == "CRLF")
                    settings.Enter = values[10];
                if (values.Length == 12 && (values[11] == "0" || values[11] == "1"))
                    settings.EnableIme = values[11] == "1";
                port = values[0];
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return settings;
        }

        public void Save(string port)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath));
                File.WriteAllLines(ProfilePath, new[] {
                    port, Baud.ToString(CultureInfo.InvariantCulture), DataBits.ToString(CultureInfo.InvariantCulture),
                    Parity.ToString(), StopBits.ToString(), Flow.ToString(), Dtr ? "1" : "0",
                    Rts ? "1" : "0", Echo ? "1" : "0", EncodingName, Enter, EnableIme ? "1" : "0"
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

}
