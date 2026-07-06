using System;
using System.Collections;
using System.Device.Wifi;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using Iot.Device.MulticastDns;
using Iot.Device.MulticastDns.Entities;
using Iot.Device.MulticastDns.Enum;
using Iot.Device.MulticastDns.EventArgs;
using nanoFramework.WebServer;
using nanoFramework.Networking;
using nanoFramework.Runtime.Native;

namespace SensorApp
{
    public class Program
    {
        private const string ApSsid = "Sensor-Setup";
        private const string ApPassword = "12345678"; // min 8 chars for WPA2, or use Open auth
        private const string SoftApIp = "192.168.4.1";

        // Feature flags — start OFF to establish a known-good baseline on the ESP32-C3.
        // Flip on one at a time (deploy + test between each) to find the faulting feature.
        public const bool EnableMdns = false;            // mDNS responder (UDP multicast)
        public const bool EnablePersistentName = false;  // persist device name to I:\ (internal flash)

        // mDNS hostname; set from the saved device name at station startup.
        private static string _mdnsHostname = "sensor.local";

        private static readonly DhcpServer _dhcp = new DhcpServer(SoftApIp);
        private static WebServer _server;
        private static WebServer _appServer;
        private static MulticastDnsService _mdns;
        private static int _connectedCount;
        private static bool _serversStarted;

        // SSIDs found by the last scan, rendered as a dropdown by ProvisioningController.
        public static string[] AvailableSsids = new string[0];
        private static bool _scanDone;

        // Captured at boot so the status page can report uptime.
        public static readonly DateTime BootUtc = DateTime.UtcNow;

        // SSID the device connected to as a station (shown on the status page).
        public static string ConnectedSsid = "";

        // The station IP address once connected (shown on the status page).
        public static string StationIp = "";

        public static void Main()
        {
            // Startup delay so the debugger always gets a window to deploy a new app,
            // even if later code faults at boot (prevents the "can't deploy" lockout).
            Debug.WriteLine("Boot: 3s delay for deploy window...");
            Thread.Sleep(3000);

            Debug.WriteLine("=== App started ===");

            try
            {
                var staConfig = Wireless80211Configuration.GetAllWireless80211Configurations()[0];

                Debug.WriteLine($"Saved SSID: '{staConfig.Ssid}'");
                bool hasWifiConfigured = !string.IsNullOrEmpty(staConfig.Ssid);

                if (hasWifiConfigured)
                {
                    Debug.WriteLine("WiFi already configured, connecting as station...");
                    ConnectAsStation(staConfig);
                }
                else
                {
                    Debug.WriteLine("No WiFi configured, starting Soft AP for provisioning...");
                    StartProvisioningMode();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"FATAL error in Main: {ex.Message}");
                Debug.WriteLine(ex.StackTrace);
            }

            Debug.WriteLine("=== Main setup complete, entering infinite sleep ===");
            Thread.Sleep(Timeout.Infinite);
        }

        private static void ConnectAsStation(Wireless80211Configuration staConfig)
        {
            Debug.WriteLine($"Attempting to connect to '{staConfig.Ssid}'...");

            bool success = WifiNetworkHelper.ConnectDhcp(
                staConfig.Ssid,
                staConfig.Password,
                requiresDateTime: false);

            Debug.WriteLine($"ConnectDhcp returned: {success}");
            Debug.WriteLine($"WifiNetworkHelper.Status: {WifiNetworkHelper.Status}");

            if (WifiNetworkHelper.HelperException != null)
            {
                Debug.WriteLine($"HelperException: {WifiNetworkHelper.HelperException}");
            }

            if (success)
            {
                var ip = NetworkInterface.GetAllNetworkInterfaces()[0].IPv4Address;
                Debug.WriteLine($"Connected! IP: {ip}");

                ConnectedSsid = staConfig.Ssid;
                StationIp = ip;

                // Start the application WebServer so the device is reachable at http://<ip>/
                try
                {
                    _appServer = new WebServer(80, HttpProtocol.Http, new[] { typeof(StatusController) });
                    _appServer.Start();
                    Debug.WriteLine($"App WebServer started. Browse to http://{ip}/");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"App WebServer failed to start: {ex.Message}");
                }

                // Advertise the device over mDNS so it is also reachable by name.
                if (EnableMdns)
                {
                    try
                    {
                        _mdnsHostname = DeviceSettings.GetDeviceName() + ".local";
                        _mdns = new MulticastDnsService();
                        _mdns.MessageReceived += OnMdnsMessage;
                        _mdns.Start();
                        Debug.WriteLine($"mDNS started. Browse to http://{_mdnsHostname}/");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"mDNS failed to start: {ex.Message}");
                    }
                }
            }
            else
            {
                Debug.WriteLine("Failed to connect with saved credentials — falling back to provisioning mode.");
                StartProvisioningMode();
            }
        }

        // Answers mDNS A-record queries for our hostname with the station IP address.
        private static void OnMdnsMessage(object sender, MessageReceivedEventArgs e)
        {
            if (e.Message == null)
            {
                return;
            }

            foreach (Question question in e.Message.GetQuestions())
            {
                if (question.QueryType == DnsResourceType.A && question.Domain == _mdnsHostname)
                {
                    var response = new Response();
                    response.AddAnswer(new ARecord(question.Domain, IPAddress.Parse(StationIp)));
                    e.Response = response;
                }
            }
        }

        private static void StartProvisioningMode()
        {
            Debug.WriteLine("Configuring Soft AP...");

            // Locate the Soft AP network interface by type (index is not guaranteed).
            NetworkInterface apInterface = null;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.WirelessAP)
                {
                    apInterface = ni;
                    break;
                }
            }

            if (apInterface == null)
            {
                Debug.WriteLine("No WirelessAP interface found — cannot start provisioning mode.");
                return;
            }

            var apConfig = WirelessAPConfiguration.GetAllWirelessAPConfigurations()[apInterface.SpecificConfigId];

            const WirelessAPConfiguration.ConfigurationOptions desiredOptions =
                WirelessAPConfiguration.ConfigurationOptions.Enable
                | WirelessAPConfiguration.ConfigurationOptions.AutoStart;

            // If the AP is already configured and up on the static IP, start serving.
            // Otherwise configure it and reboot so AutoStart brings the AP up on next boot
            // (the ESP32 network stack cannot start the Soft AP mid-session).
            bool alreadyUp = apConfig.Options == desiredOptions
                             && apInterface.IPv4Address == SoftApIp;

            if (!alreadyUp)
            {
                apInterface.EnableStaticIPv4(SoftApIp, "255.255.255.0", SoftApIp);

                apConfig.Ssid = ApSsid;
                apConfig.Authentication = System.Net.NetworkInformation.AuthenticationType.WPA2;
                apConfig.Password = ApPassword;
                apConfig.MaxConnections = 1;
                apConfig.Options = desiredOptions;

                Debug.WriteLine($"AP SSID set to: '{apConfig.Ssid}'");
                Debug.WriteLine($"AP Options set to: {apConfig.Options}");

                apConfig.SaveConfiguration();
                Debug.WriteLine("Soft AP configured; rebooting to activate...");

                Thread.Sleep(500);
                Power.RebootDevice();
                return;
            }

            Debug.WriteLine($"Soft AP is up. Connect to '{ApSsid}' and browse to http://{SoftApIp}/");

            // Scan for nearby networks now — while the AP is up but before a client
            // connects — so the channel-hopping scan won't drop a connected phone.
            ScanNetworks();

            // Start the DHCP server and WebServer only once a station associates.
            // Binding the sockets before a client is connected can fail on ESP32.
            NetworkChange.NetworkAPStationChanged += OnApStationChanged;
        }

        // Scans for visible WiFi networks and caches their SSIDs in AvailableSsids.
        private static void ScanNetworks()
        {
            try
            {
                WifiAdapter adapter = WifiAdapter.FindAllAdapters()[0];
                _scanDone = false;
                adapter.AvailableNetworksChanged += OnAvailableNetworksChanged;
                adapter.ScanAsync();

                // Wait (up to ~5 s) for the scan-complete event to populate the report.
                for (int i = 0; i < 50 && !_scanDone; i++)
                {
                    Thread.Sleep(100);
                }

                var found = new ArrayList();
                foreach (WifiAvailableNetwork net in adapter.NetworkReport.AvailableNetworks)
                {
                    string ssid = net.Ssid;
                    if (!string.IsNullOrEmpty(ssid) && ssid != ApSsid && !found.Contains(ssid))
                    {
                        found.Add(ssid);
                    }
                }

                AvailableSsids = (string[])found.ToArray(typeof(string));
                Debug.WriteLine($"WiFi scan found {AvailableSsids.Length} network(s).");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"WiFi scan failed: {ex.Message}");
            }
        }

        private static void OnAvailableNetworksChanged(WifiAdapter sender, object e)
        {
            _scanDone = true;
        }

        private static void OnApStationChanged(int networkIndex, NetworkAPStationEventArgs e)
        {
            Debug.WriteLine($"NetworkAPStationChanged Connected:{e.IsConnected} Station:{e.StationIndex}");

            if (e.IsConnected)
            {
                _connectedCount++;

                if (_connectedCount == 1 && !_serversStarted)
                {
                    _serversStarted = true;

                    // Give the association a moment to settle before binding sockets.
                    Thread.Sleep(2000);

                    _dhcp.Start();

                    try
                    {
                        _server = new WebServer(80, HttpProtocol.Http, new[] { typeof(ProvisioningController) });
                        _server.Start();
                        Debug.WriteLine("WebServer.Start() called successfully.");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"WebServer failed to start: {ex.Message}");
                        Debug.WriteLine(ex.StackTrace);
                    }
                }
            }
            else
            {
                if (_connectedCount > 0)
                {
                    _connectedCount--;

                    if (_connectedCount == 0 && _serversStarted)
                    {
                        _dhcp.Stop();

                        if (_server != null)
                        {
                            _server.Stop();
                            _server = null;
                        }

                        _serversStarted = false;
                    }
                }
            }
        }
    }
}

//public static void Maisssn()
//        {
//            var server = new SerialCommandServer("COM5"); // pick the right port for your board

//            server.On("hello", args => "Hello, World!");

//            server.On("led", args =>
//            {
//                if (args.Length == 0) return "ERR missing arg (on/off)";
//                bool on = args[0].ToLower() == "on";
//                // ledPin.Write(on ? PinValue.High : PinValue.Low);
//                return $"OK led {(on ? "on" : "off")}";
//            });

//            server.On("status", args => $"OK uptime={22}ms");

//            server.Start();

//            Thread.Sleep(Timeout.Infinite);
//        }
//    }
//}
