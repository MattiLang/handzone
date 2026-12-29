/*
 *The MIT License (MIT)
 * Copyright (c) 2025 NewMedia Centre - Delft University of Technology
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy of this software
 * and associated documentation files (the "Software"), to deal in the Software without restriction,
 * including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense,
 * and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so,
 * subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in all copies or substantial
 * portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED
 * TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
 * THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
 * TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
 */

#region

using System;
using UnityEngine;

#endregion

/// <summary>
/// Which HANDZONe server the client uses: the address the user chose last (kept on this PC), or the one set on
/// <see cref="GlobalClient"/> in the MainMenu scene. Only an address: never a login, PIN or key.
/// </summary>
public static class ServerSettings
{
    private const string SavedKey = "handzone.server";
    private const int DefaultPort = 3000;

    /// <summary>The servers offered by name. The robot server for the lab runs on Aurora, on the lab network.</summary>
    public static readonly (string Name, string Address)[] Known =
    {
        ("Lab server", "http://192.168.0.11:3000"),
        ("This PC", "http://127.0.0.1:3000")
    };

    /// <summary>
    /// Reads an address as typed: "192.168.0.11", "server.example:3000" or "https://server.example". Without http or
    /// https it is http on port 3000; with it, the port is that scheme's own unless given.
    /// </summary>
    public static bool TryParse(string text, out Uri address)
    {
        address = null;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return false;

        var hasScheme = text.Contains("://");
        if (!Uri.TryCreate(hasScheme ? text : "http://" + text, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) || uri.PathAndQuery != "/") return false;

        var port = !hasScheme && !text.TrimEnd('/').EndsWith(":" + uri.Port) ? DefaultPort : uri.Port;
        address = new UriBuilder(uri.Scheme, uri.Host, port).Uri;
        return true;
    }

    /// <summary>The address chosen before on this PC, if any.</summary>
    public static bool TryLoad(out Uri address) => TryParse(PlayerPrefs.GetString(SavedKey, ""), out address);

    public static void Save(Uri address)
    {
        PlayerPrefs.SetString(SavedKey, address.ToString());
        PlayerPrefs.Save();
    }

    /// <summary>The server's name for the user, or its address when it is not one of <see cref="Known"/>.</summary>
    public static string DisplayName(string url)
    {
        if (!TryParse(url, out var address)) return url;
        foreach (var known in Known)
            if (TryParse(known.Address, out var knownAddress) && knownAddress == address) return known.Name;
        return address.IsDefaultPort ? address.Host : address.Authority;
    }
}
