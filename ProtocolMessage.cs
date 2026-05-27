using System;
using System.Globalization;

namespace ProyectoProgramables
{
    internal static class ProtocolMessage
    {
        private const string Version = "V1";
        private static int sequence;

        public static string CreateCommand(string command)
        {
            var seq = System.Threading.Interlocked.Increment(ref sequence);
            var body = string.Format(CultureInfo.InvariantCulture, "{0}|{1}|CMD|{2}", Version, seq, command);
            return string.Format(CultureInfo.InvariantCulture, "{0}|{1:X2}", body, Checksum(body));
        }

        public static string CreateMove(double centimeters, int speed)
        {
            var seq = System.Threading.Interlocked.Increment(ref sequence);
            var body = string.Format(CultureInfo.InvariantCulture, "{0}|{1}|MOV|{2:0.0},{3}", Version, seq, centimeters, speed);
            return string.Format(CultureInfo.InvariantCulture, "{0}|{1:X2}", body, Checksum(body));
        }

        public static string CreateTurn(double degrees, int speed)
        {
            var seq = System.Threading.Interlocked.Increment(ref sequence);
            var body = string.Format(CultureInfo.InvariantCulture, "{0}|{1}|TRN|{2:0.0},{3}", Version, seq, degrees, speed);
            return string.Format(CultureInfo.InvariantCulture, "{0}|{1:X2}", body, Checksum(body));
        }

        public static string CreateAutoStatus(int currentSegment, int totalSegments, double remainingCentimeters)
        {
            var seq = System.Threading.Interlocked.Increment(ref sequence);
            var body = string.Format(CultureInfo.InvariantCulture, "{0}|{1}|AUTO|{2},{3},{4:0.0}", Version, seq, currentSegment, totalSegments, remainingCentimeters);
            return string.Format(CultureInfo.InvariantCulture, "{0}|{1:X2}", body, Checksum(body));
        }

        private static byte Checksum(string text)
        {
            byte value = 0;
            foreach (char c in text)
            {
                value ^= (byte)c;
            }
            return value;
        }
    }
}
