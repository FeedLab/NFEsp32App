using System;
using nanoFramework.WebServer;

// Served in station mode (after the device has joined the home WiFi).
// Reachable at http://<device-ip>/ and shows basic device status.
public class StatusController
{
    [Route("/")]
    [Method("GET")]
    public void Index(WebServerEventArgs e)
    {
        TimeSpan up = DateTime.UtcNow - SensorApp.Program.BootUtc;
        string uptime = $"{up.Days}d {Pad(up.Hours)}:{Pad(up.Minutes)}:{Pad(up.Seconds)}";

        string html =
            "<!DOCTYPE html><html><head>" +
            "<meta charset='utf-8'>" +
            "<meta name='viewport' content='width=device-width, initial-scale=1'>" +
            "<title>Device Status</title>" +
            "<style>" +
            "body{font-family:sans-serif;font-size:16px;margin:0;padding:24px;background:#f2f2f2;}" +
            ".card{max-width:420px;margin:0 auto;background:#fff;padding:20px;border-radius:10px;" +
            "box-shadow:0 1px 4px rgba(0,0,0,.2);}" +
            "h2{margin-top:0;}" +
            "table{width:100%;border-collapse:collapse;}" +
            "td{padding:8px 4px;border-bottom:1px solid #eee;}" +
            "td.k{font-weight:bold;width:40%;}" +
            "</style></head><body><div class='card'>" +
            "<h2>Device Status</h2>" +
            "<table>" +
            Row("Network", SensorApp.Program.ConnectedSsid) +
            Row("IP address", SensorApp.Program.StationIp) +
            Row("Uptime", uptime) +
            "</table>" +
            "</div></body></html>";

        WebServer.OutputAsStream(e.Context.Response, html);
    }

    private static string Row(string key, string value)
    {
        return "<tr><td class='k'>" + key + "</td><td>" + value + "</td></tr>";
    }

    private static string Pad(int n)
    {
        return n < 10 ? "0" + n : n.ToString();
    }
}
