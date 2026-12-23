using System;
using System.IO;
using System.Threading.Tasks;

namespace PowerUI
{
    internal static class DurgodBattery
    {
        internal static bool IsSupported(HidDevice device)
        {
            return device.VendorId == 0x2f68 && device.ProductId == 0x0082
                && string.Equals(device.Product, "DURGOD-K320w", StringComparison.OrdinalIgnoreCase)
                && device.Capabilities.UsagePage == 0xffc2 && device.Capabilities.Usage == 0x0002
                && device.InputReportIds == "0" && device.OutputReportIds == "0"
                && device.Capabilities.InputLength == 65 && device.Capabilities.OutputLength == 65;
        }

        internal static BatteryReading Read(HidDevice device, int timeoutMilliseconds, Action<string> trace)
        {
            if (!IsSupported(device)) throw new InvalidOperationException("Not a matched DURGOD K320w interface.");
            using (var handle = HidNative.CreateFile(device.Path, 0xc0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception();
                using (var stream = new FileStream(handle, FileAccess.ReadWrite, 65, true))
                {
                    var exchange = Exchange(stream, device.Identity, trace);
                    if (Task.WaitAny(new Task[] { exchange }, timeoutMilliseconds) < 0)
                    {
                        stream.Dispose();
                        exchange.ContinueWith(t => { var observed = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        throw new TimeoutException("DURGOD K320w did not return a valid battery response. It may be sleeping.");
                    }
                    return exchange.GetAwaiter().GetResult();
                }
            }
        }

        private static async Task<BatteryReading> Exchange(FileStream stream, string deviceId, Action<string> trace)
        {
            // Read-only status/battery handshake; write must complete before reading on overlapped Win32 HID streams.
            var request = new byte[65];
            request[0] = 0;
            request[1] = 0x03;
            request[2] = 0x07;
            request[3] = 0xe3;
            if (trace != null) trace("TX battery query: " + BitConverter.ToString(request));
            await stream.WriteAsync(request, 0, request.Length).ConfigureAwait(false);
            var response = new byte[65];
            while (true)
            {
                int length = await stream.ReadAsync(response, 0, response.Length).ConfigureAwait(false);
                if (length == 0) throw new IOException("DURGOD K320w stopped returning reports.");
                var reading = Parse(response, length, deviceId, trace);
                if (reading != null) return reading;
            }
        }

        internal static BatteryReading Parse(byte[] response, int length, string deviceId, Action<string> trace = null)
        {
            if (response == null || length < 10 || response[0] != 0 || response[1] != 0x83 || response[2] != 0x07 || response[3] != 0xe3)
                return null;
            if (trace != null) trace("RX battery response: " + BitConverter.ToString(response, 0, Math.Min(length, 16)));
            if (response[7] != 0)
            {
                if (trace != null) trace("RX ignored dongle state packet: " + BitConverter.ToString(response, 0, Math.Min(length, 16)));
                return null;
            }
            byte percent = response[8];
            byte state = response[9];
            if (percent > 100 || (state != 1 && state != 2 && state != 4))
                throw new IOException("Invalid DURGOD K320w battery percentage or state.");
            return new BatteryReading
            {
                Percent = (state == 2 && percent == 0) ? -1 : percent,
                Charging = state == 2,
                ReadAtUtc = DateTime.UtcNow,
                ReceiverVid = 0x2f68,
                ReceiverPid = 0x0082,
                DeviceName = "DURGOD K320w",
                DeviceId = deviceId
            };
        }
    }
}
