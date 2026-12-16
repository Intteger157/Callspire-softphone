#if WINDOWS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Softphone
{
    public class AudioDeviceInfo
    {
        public int DeviceNumber { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Guid { get; set; } = string.Empty;
        internal string? CaptureEndpointId { get; init; }

        public override string ToString()
        {
            return Name;
        }
    }

    public static class AudioDeviceHelper
    {
        private const uint QueryEndpointId = 0x0811;
        private const uint QueryEndpointIdSize = 0x0812;

        [DllImport("winmm.dll")]
        private static extern uint waveInMessage(IntPtr device, uint message, IntPtr parameter, IntPtr size);

        [DllImport("winmm.dll")]
        private static extern uint waveOutMessage(IntPtr device, uint message, IntPtr parameter, IntPtr size);

        internal static string? GetEndpointId(int waveDeviceIndex, DataFlow flow)
        {
            // WinMM device numbers and Core Audio enumeration positions are unrelated.
            Func<IntPtr, uint, IntPtr, IntPtr, uint> send = flow == DataFlow.Capture ? waveInMessage : waveOutMessage;
            var device = new IntPtr(waveDeviceIndex);
            var sizeBuffer = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                if (send(device, QueryEndpointIdSize, sizeBuffer, IntPtr.Zero) != 0)
                    return null;

                int size = Marshal.ReadInt32(sizeBuffer);
                if (size < sizeof(char) || size % sizeof(char) != 0)
                    return null;

                var endpointBuffer = Marshal.AllocHGlobal(size);
                try
                {
                    return send(device, QueryEndpointId, endpointBuffer, new IntPtr(size)) == 0
                        ? Marshal.PtrToStringUni(endpointBuffer, size / sizeof(char) - 1) : null;
                }
                finally
                {
                    Marshal.FreeHGlobal(endpointBuffer);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(sizeBuffer);
            }
        }

        public static List<AudioDeviceInfo> GetMicrophones()
        {
            var devices = new List<AudioDeviceInfo>();
            
            try
            {
                for (int i = 0; i < WaveIn.DeviceCount; i++)
                {
                    var capabilities = WaveIn.GetCapabilities(i);
                    devices.Add(new AudioDeviceInfo
                    {
                        DeviceNumber = i,
                        Name = capabilities.ProductName,
                        Guid = capabilities.NameGuid.ToString(),
                        CaptureEndpointId = GetEndpointId(i, DataFlow.Capture)
                    });
                }
            }
            catch (Exception)
            {
                // Если не удалось получить устройства, возвращаем пустой список
            }

            return devices;
        }

        public static List<AudioDeviceInfo> GetSpeakers()
        {
            var devices = new List<AudioDeviceInfo>();
            
            try
            {
                for (int i = 0; i < WaveOut.DeviceCount; i++)
                {
                    var capabilities = WaveOut.GetCapabilities(i);
                    devices.Add(new AudioDeviceInfo
                    {
                        DeviceNumber = i,
                        Name = capabilities.ProductName,
                        Guid = capabilities.NameGuid.ToString()
                    });
                }
            }
            catch (Exception)
            {
                // Если не удалось получить устройства, возвращаем пустой список
            }

            return devices;
        }

        public static AudioDeviceInfo? GetDefaultMicrophone()
        {
            var microphones = GetMicrophones();
            return microphones.FirstOrDefault();
        }

        public static AudioDeviceInfo? GetDefaultSpeaker()
        {
            var speakers = GetSpeakers();
            return speakers.FirstOrDefault();
        }
    }
}


#endif // WINDOWS
