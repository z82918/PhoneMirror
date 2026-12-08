using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AirPlay.Listeners;
using AirPlay.Models;
using Makaretu.Dns;

namespace AirPlay
{
    /// <summary>
    /// AirPlay 2 receiver: advertises mDNS services and hosts the RTSP /
    /// mirroring / audio listeners needed for iPhone screen mirroring.
    /// </summary>
    public class AirPlayReceiver : IRtspReceiver, IAirPlayReceiver
    {
        public event EventHandler<decimal> OnSetVolumeReceived;
        public event EventHandler<H264Data> OnH264DataReceived;
        public event EventHandler<PcmData> OnPCMDataReceived;
        public event EventHandler OnAudioFlushReceived;

        public const string AirPlayType = "_airplay._tcp";
        public const string AirTunesType = "_raop._tcp";

        private MulticastService _mdns = null;
        private ServiceDiscovery _sd = null;
        private AirTunesListener _airTunesListener = null;
        private readonly string _instance;
        private readonly ushort _airTunesPort;
        private readonly ushort _airPlayPort;
        private readonly string _deviceId;

        public AirPlayReceiver(string instance, ushort airTunesPort = 5000, ushort airPlayPort = 7000, string deviceId = "11:22:33:44:55:66")
        {
            _airTunesPort = airTunesPort;
            _airPlayPort = airPlayPort;
            _deviceId = deviceId;
            _instance = instance ?? throw new ArgumentNullException(nameof(instance));

            _airTunesListener = new AirTunesListener(this, _airTunesPort, _airPlayPort);
        }

        public async Task StartListeners(CancellationToken cancellationToken)
        {
            await _airTunesListener.StartAsync(cancellationToken).ConfigureAwait(false);
        }

        public Task StartMdnsAsync()
        {
            if (string.IsNullOrWhiteSpace(_deviceId))
            {
                throw new ArgumentNullException(_deviceId);
            }

            var rDeviceId = new Regex("^(([0-9a-fA-F][0-9a-fA-F]):){5}([0-9a-fA-F][0-9a-fA-F])$");
            var mDeviceId = rDeviceId.Match(_deviceId);
            if (!mDeviceId.Success)
            {
                throw new ArgumentException("Device id must be a mac address", _deviceId);
            }

            var deviceIdInstance = string.Join(string.Empty, mDeviceId.Groups[2].Captures) + mDeviceId.Groups[3].Value;

            _mdns = new MulticastService();
            _sd = new ServiceDiscovery(_mdns);

            // Internally 'ServiceProfile' create the SRV record
            var airTunes = new ServiceProfile($"{deviceIdInstance}@{_instance}", AirTunesType, _airTunesPort);
            airTunes.AddProperty("ch", "2");
            airTunes.AddProperty("cn", "2,3");
            airTunes.AddProperty("et", "0,3,5");
            airTunes.AddProperty("md", "0,1,2");
            airTunes.AddProperty("sr", "44100");
            airTunes.AddProperty("ss", "16");
            airTunes.AddProperty("da", "true");
            airTunes.AddProperty("sv", "false");
            airTunes.AddProperty("ft", "0x5A7FFFF7,0x1E");
            airTunes.AddProperty("am", "AppleTV5,3");
            airTunes.AddProperty("pk", "29fbb183a58b466e05b9ab667b3c429d18a6b785637333d3f0f3a34baa89f45e");
            airTunes.AddProperty("sf", "0x4");
            airTunes.AddProperty("tp", "UDP");
            airTunes.AddProperty("vn", "65537");
            airTunes.AddProperty("vs", "220.68");
            airTunes.AddProperty("vv", "2");

            // Internally 'ServiceProfile' create the SRV record
            var airPlay = new ServiceProfile(_instance, AirPlayType, _airPlayPort);
            airPlay.AddProperty("deviceid", _deviceId);
            airPlay.AddProperty("features", "0x5A7FFFF7,0x1E");
            airPlay.AddProperty("flags", "0x4");
            airPlay.AddProperty("model", "AppleTV5,3");
            airPlay.AddProperty("pk", "29fbb183a58b466e05b9ab667b3c429d18a6b785637333d3f0f3a34baa89f45e");
            airPlay.AddProperty("pi", "aa072a95-0318-4ec3-b042-4992495877d3");
            airPlay.AddProperty("srcvers", "220.68");
            airPlay.AddProperty("vv", "2");

            _sd.Advertise(airTunes);
            _sd.Advertise(airPlay);

            _mdns.Start();

            return Task.CompletedTask;
        }

        public void StopMdns()
        {
            _sd?.Dispose();
            _mdns?.Dispose();
            _mdns = null;
            _sd = null;
        }

        public void OnSetVolume(decimal volume)
        {
            OnSetVolumeReceived?.Invoke(this, volume);
        }

        public void OnData(H264Data data)
        {
            OnH264DataReceived?.Invoke(this, data);
        }

        public void OnPCMData(PcmData data)
        {
            OnPCMDataReceived?.Invoke(this, data);
        }

        public void OnAudioFlush()
        {
            OnAudioFlushReceived?.Invoke(this, EventArgs.Empty);
        }
    }
}
