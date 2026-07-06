using System;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Threading;
using nanoFramework.WebServer;
using nanoFramework.Networking;
using nanoFramework.Runtime.Native;

public class ProvisioningController
{
    [Route("/")]
    [Method("GET")]
    public void Index(WebServerEventArgs e)
    {
        // Build the <option> list from the SSIDs found during the pre-connect scan.
        string options = "";
        foreach (string s in SensorApp.Program.AvailableSsids)
        {
            options += "<option value='" + s + "'>" + s + "</option>";
        }
        if (options.Length == 0)
        {
            options = "<option value=''>(no networks found - type below)</option>";
        }

        string html =
            "<!DOCTYPE html><html><head>" +
            "<meta charset='utf-8'>" +
            "<meta name='viewport' content='width=device-width, initial-scale=1'>" +
            "<title>WiFi Setup</title>" +
            "<style>" +
            "body{font-family:sans-serif;font-size:16px;margin:0;padding:24px;background:#f2f2f2;}" +
            ".card{max-width:420px;margin:0 auto;background:#fff;padding:20px;border-radius:10px;" +
            "box-shadow:0 1px 4px rgba(0,0,0,.2);}" +
            "h2{margin-top:0;}" +
            "label{display:block;margin:14px 0 4px;font-weight:bold;}" +
            "select,input{width:100%;box-sizing:border-box;padding:10px;font-size:16px;" +
            "border:1px solid #ccc;border-radius:6px;}" +
            "button{width:100%;margin-top:20px;padding:12px;font-size:16px;border:0;" +
            "border-radius:6px;background:#0a7aa7;color:#fff;}" +
            "</style></head><body><div class='card'>" +
            "<h2>WiFi Setup</h2>" +
            "<form action='/save' method='GET'>" +
            "<label>Device name</label>" +
            "<input name='devicename' value='" + SensorApp.DeviceSettings.GetDeviceName() + "' placeholder='sensor'>" +
            "<label>Network</label>" +
            "<select name='ssid'>" + options + "</select>" +
            "<label>Or enter SSID (hidden networks)</label>" +
            "<input name='ssidManual' placeholder='optional'>" +
            "<label>Password</label>" +
            "<input name='password' type='password'>" +
            "<button type='submit'>Connect</button>" +
            "</form></div></body></html>";

        WebServer.OutputAsStream(e.Context.Response, html);
    }

    [Route("save")]
    [Method("GET")]
    public void Save(WebServerEventArgs e)
    {
        var query = WebServer.DecodeParam(e.Context.Request.RawUrl);
        string ssid = null, ssidManual = null, password = null, devicename = null;

        foreach (var p in query)
        {
            if (p.Name == "ssid") ssid = p.Value;
            if (p.Name == "ssidManual") ssidManual = p.Value;
            if (p.Name == "password") password = p.Value;
            if (p.Name == "devicename") devicename = p.Value;
        }

        // Manual entry takes precedence (hidden networks or an empty scan list).
        if (!string.IsNullOrEmpty(ssidManual)) ssid = ssidManual;

        if (string.IsNullOrEmpty(ssid))
        {
            WebServer.OutputAsStream(e.Context.Response, "Missing SSID");
            return;
        }

        // Persist the (sanitized) device name for use as the mDNS hostname after reboot.
        string hostname = SensorApp.DeviceSettings.Sanitize(devicename);
        SensorApp.DeviceSettings.SaveDeviceName(hostname);

        var staConfig = Wireless80211Configuration.GetAllWireless80211Configurations()[0];
        staConfig.Ssid = ssid;
        staConfig.Password = password;
        staConfig.Authentication = System.Net.NetworkInformation.AuthenticationType.WPA2;
        staConfig.Encryption = System.Net.NetworkInformation.EncryptionType.WPA2;
        staConfig.Options = Wireless80211Configuration.ConfigurationOptions.AutoConnect
                           | Wireless80211Configuration.ConfigurationOptions.Enable;
        staConfig.SaveConfiguration();

        // Disable the Soft AP so next boot goes straight to station mode
        var apConfig = WirelessAPConfiguration.GetAllWirelessAPConfigurations()[0];
        apConfig.Options = WirelessAPConfiguration.ConfigurationOptions.None;
        apConfig.SaveConfiguration();

        WebServer.OutputAsStream(e.Context.Response,
            "<!DOCTYPE html><html><head><meta name='viewport' content='width=device-width, initial-scale=1'></head>" +
            "<body style='font-family:sans-serif;padding:24px'><h2>Saved! Rebooting...</h2>" +
            "<p>Once connected, reach the device at <b>http://" + hostname + ".local/</b></p>" +
            "</body></html>");

        Thread.Sleep(1000);
        Power.RebootDevice();
    }
}