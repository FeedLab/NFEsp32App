using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SensorApp
{
    // Minimal DHCP server for use while the device is running as a WiFi Soft AP.
    // nanoFramework's ESP32 Soft AP does not hand out addresses to connecting
    // clients, so without this a phone joining the AP never gets an IP.
    // Adapted from the community sample lsd-techno/WiFiAP (DHCPserver.cs +
    // DhcpMessage.cs), flattened into one file and parameterised on the AP IP.
    public class DhcpServer
    {
        private const int DhcpPort = 67;
        private const int DhcpClientPort = 68;

        private readonly string _apIp;

        private byte[] _dhcpIp;
        private Socket _listener;
        private Socket _sender;
        private Thread _thread;
        private bool _listening;

        public DhcpServer(string apIp)
        {
            _apIp = apIp;
        }

        public bool Start()
        {
            if (_listener != null)
            {
                return true;
            }

            try
            {
                // Listen for broadcast DHCP DISCOVER/REQUEST on port 67.
                _listener = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                IPAddress broadcast = new IPAddress(0xFFFFFFFF);
                _listener.Bind(new IPEndPoint(broadcast, DhcpPort));

                // Reply as a broadcast from the AP address to the client port 68.
                _sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _sender.Bind(new IPEndPoint(IPAddress.Parse(_apIp), 0));
                _sender.SetSocketOption(SocketOptionLevel.Udp, SocketOptionName.Broadcast, true);
                _sender.Connect(new IPEndPoint(IPAddress.Parse("255.255.255.255"), DhcpClientPort));

                // Dirty dynamic pool: start from the AP IP and increment the last octet.
                _dhcpIp = IPAddress.Parse(_apIp).GetAddressBytes();

                _thread = new Thread(RunServer);
                _thread.Start();
                return true;
            }
            catch (SocketException ex)
            {
                Debug.WriteLine($"DHCP: ** Socket exception: {ex.Message} error code {ex.ErrorCode} **");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"DHCP: ** Exception: {ex.Message} **");
            }

            return false;
        }

        public void Stop()
        {
            _listening = false;
        }

        private void RunServer()
        {
            _listening = true;

            byte[] buffer = new byte[1024];
            Debug.WriteLine("DHCP: start listen...");

            while (_listening)
            {
                int bytes = _listener.Available;

                if (bytes > 0)
                {
                    bytes = _listener.Receive(buffer);
                    Debug.WriteLine($"DHCP: <- Read {bytes} bytes");

                    DhcpMessage request = new DhcpMessage();
                    request.Parse(ref buffer);
                    string host = request.HostName;

                    switch (request.MessageType)
                    {
                        case DhcpMessageType.Discover:
                            // Increment dynamic IP (wrap .2 .. .254).
                            if (_dhcpIp[3] < 254)
                            {
                                _dhcpIp[3]++;
                            }
                            else
                            {
                                _dhcpIp[3] = 2;
                            }

                            Debug.WriteLine($"DHCP: Discover from host: {host}");
                            _sender.Send(request.Offer(new IPAddress(_dhcpIp).ToString(), "255.255.255.0", _apIp));
                            Debug.WriteLine("DHCP: -> Sent Offer to client");
                            break;

                        case DhcpMessageType.Request:
                            Debug.WriteLine($"DHCP: Request from host: {host} for {request.RequestedIpAddress}");
                            _sender.Send(request.Ack(request.RequestedIpAddress, "255.255.255.0", _apIp));
                            Debug.WriteLine("DHCP: -> Sent Ack to client");
                            break;

                        default:
                            Debug.WriteLine($"DHCP: Unknown ({request.MessageType}) from host: {host}");
                            break;
                    }
                }
                else
                {
                    // Free CPU time when there is nothing to read.
                    Thread.Sleep(100);
                }
            }

            try
            {
                _listener.Close();
                _sender.Close();
            }
            catch
            {
                // ignore errors while closing
            }

            _listener = null;
            _sender = null;
            Debug.WriteLine("DHCP: stopped");
        }
    }

    // Parses an incoming BOOTP/DHCP packet and builds OFFER/ACK replies.
    public class DhcpMessage
    {
        private const int PacketSize = 300;
        private const int OptionsOffset = 240;

        private DhcpOperation _operationCode;
        private HardwareType _hardwareType;
        private byte _hardwareAddressLength;
        private byte _hops;
        private uint _transactionId;
        private ushort _secondsElapsed;
        private ushort _flags;
        private IPAddress _clientIpAddress;
        private IPAddress _yourIpAddress;
        private IPAddress _serverIpAddress;
        private IPAddress _gatewayIpAddress;
        private byte[] _clientHardwareAddress;
        private byte[] _cookie;
        private byte[] _options;

        public void Parse(ref byte[] packet)
        {
            _operationCode = (DhcpOperation)packet[0];
            _hardwareType = (HardwareType)packet[1];
            _hardwareAddressLength = packet[2];
            _hops = packet[3];
            _transactionId = BitConverter.ToUInt32(packet, 4);
            _secondsElapsed = BitConverter.ToUInt16(packet, 8);
            _flags = BitConverter.ToUInt16(packet, 10);
            _clientIpAddress = new IPAddress(BitConverter.GetBytes(BitConverter.ToUInt32(packet, 12)));
            _yourIpAddress = new IPAddress(BitConverter.GetBytes(BitConverter.ToUInt32(packet, 16)));
            _serverIpAddress = new IPAddress(BitConverter.GetBytes(BitConverter.ToUInt32(packet, 20)));
            _gatewayIpAddress = new IPAddress(BitConverter.GetBytes(BitConverter.ToUInt32(packet, 24)));

            _clientHardwareAddress = new byte[_hardwareAddressLength];
            Array.Copy(packet, 28, _clientHardwareAddress, 0, _hardwareAddressLength);

            _cookie = new byte[4];
            Array.Copy(packet, 236, _cookie, 0, 4);

            int offset = OptionsOffset;
            if (packet[offset] != 0)
            {
                while (packet[offset] != 0xff)
                {
                    offset++;                    // option code
                    int optlen = packet[offset++]; // option length
                    offset += optlen;
                }

                _options = new byte[offset - OptionsOffset + 1];
                Array.Copy(packet, OptionsOffset, _options, 0, _options.Length);
            }
        }

        private byte[] Build()
        {
            byte[] packet = new byte[PacketSize];
            packet[0] = (byte)_operationCode;
            packet[1] = (byte)_hardwareType;
            packet[2] = _hardwareAddressLength;
            packet[3] = _hops;
            BitConverter.GetBytes(_transactionId).CopyTo(packet, 4);
            BitConverter.GetBytes(_secondsElapsed).CopyTo(packet, 8);
            BitConverter.GetBytes(_flags).CopyTo(packet, 10);
            _clientIpAddress.GetAddressBytes().CopyTo(packet, 12);
            _yourIpAddress.GetAddressBytes().CopyTo(packet, 16);
            _serverIpAddress.GetAddressBytes().CopyTo(packet, 20);
            _gatewayIpAddress.GetAddressBytes().CopyTo(packet, 24);
            _clientHardwareAddress.CopyTo(packet, 28);
            _cookie.CopyTo(packet, 236);
            _options.CopyTo(packet, 240);
            return packet;
        }

        private void ResetOptions()
        {
            _options = new byte[PacketSize - OptionsOffset];
            _options[0] = 0xff;
        }

        private void AddOption(ref byte[] optionData)
        {
            int offset = 0;
            while (_options[offset] != 0xff)
            {
                offset++;                       // option code
                int optlen = _options[offset++]; // option length
                offset += optlen;
            }

            optionData.CopyTo(_options, offset);
            _options[offset + optionData.Length] = 0xff; // set end of options
        }

        private void AddOption(DhcpOptionCode optType, byte[] optData)
        {
            byte[] entry = new byte[2 + optData.Length];
            entry[0] = (byte)optType;
            entry[1] = (byte)optData.Length;
            optData.CopyTo(entry, 2);
            AddOption(ref entry);
        }

        private byte[] BuildReply(DhcpMessageType type, string clientIp, string mask, string serverIp)
        {
            _operationCode = DhcpOperation.BootReply;
            _yourIpAddress = IPAddress.Parse(clientIp);
            ResetOptions();
            AddOption(DhcpOptionCode.DhcpMessageType, new byte[] { (byte)type });
            AddOption(DhcpOptionCode.SubnetMask, IPAddress.Parse(mask).GetAddressBytes());
            AddOption(DhcpOptionCode.DhcpAddress, IPAddress.Parse(serverIp).GetAddressBytes());
            return Build();
        }

        public byte[] Offer(string clientIp, string mask, string serverIp)
        {
            return BuildReply(DhcpMessageType.Offer, clientIp, mask, serverIp);
        }

        public byte[] Ack(string clientIp, string mask, string serverIp)
        {
            return BuildReply(DhcpMessageType.Ack, clientIp, mask, serverIp);
        }

        private int FindOption(DhcpOptionCode lookFor)
        {
            int offset = 0;
            if (_options[offset] != 0)
            {
                while (_options[offset] != 0xff)
                {
                    byte code = _options[offset++];
                    int optlen = _options[offset++];
                    if ((DhcpOptionCode)code == lookFor)
                    {
                        return offset - 2;
                    }

                    offset += optlen;
                }
            }

            return -1;
        }

        private bool ContainsOption(DhcpOptionCode lookFor)
        {
            return FindOption(lookFor) != -1;
        }

        private byte[] GetOption(DhcpOptionCode lookFor)
        {
            int offset = FindOption(lookFor);
            if (offset == -1)
            {
                return null;
            }

            byte[] value = new byte[_options[offset + 1]];
            Array.Copy(_options, offset + 2, value, 0, value.Length);
            return value;
        }

        private bool OptionsInvalid()
        {
            return _options == null || _options.Length == 0;
        }

        public DhcpMessageType MessageType
        {
            get
            {
                if (OptionsInvalid() || !ContainsOption(DhcpOptionCode.DhcpMessageType))
                {
                    return DhcpMessageType.Unknown;
                }

                return (DhcpMessageType)GetOption(DhcpOptionCode.DhcpMessageType)[0];
            }
        }

        public string HostName
        {
            get
            {
                if (OptionsInvalid() || !ContainsOption(DhcpOptionCode.Hostname))
                {
                    return string.Empty;
                }

                byte[] data = GetOption(DhcpOptionCode.Hostname);
                return Encoding.UTF8.GetString(data, 0, data.Length);
            }
        }

        public string RequestedIpAddress
        {
            get
            {
                if (OptionsInvalid() || !ContainsOption(DhcpOptionCode.RequestedIpAddress))
                {
                    return string.Empty;
                }

                return new IPAddress(GetOption(DhcpOptionCode.RequestedIpAddress)).ToString();
            }
        }
    }

    public enum DhcpOperation : byte
    {
        BootRequest = 0x01,
        BootReply = 0x02
    }

    public enum HardwareType : byte
    {
        Ethernet = 0x01
    }

    public enum DhcpMessageType : byte
    {
        Unknown = 0x00,
        Discover = 0x01,
        Offer = 0x02,
        Request = 0x03,
        Decline = 0x04,
        Ack = 0x05,
        Nak = 0x06,
        Release = 0x07,
        Inform = 0x08
    }

    public enum DhcpOptionCode : byte
    {
        Pad = 0x00,
        SubnetMask = 0x01,
        Router = 0x03,
        DomainNameServer = 0x06,
        Hostname = 0x0C,
        RequestedIpAddress = 0x32,
        AddressTime = 0x33,
        DhcpMessageType = 0x35,
        DhcpAddress = 0x36,
        End = 0xFF
    }
}
