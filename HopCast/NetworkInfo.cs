// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Net.NetworkInformation;

namespace HopCast
{
    internal static class NetworkInfo
    {
        // What kind of link carries this laptop-side IPv4 address? We only say "Wired USB" when the address
        // really belongs to the Apple USB network adapter, never as decoration.
        public static string Describe(string localIp)
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.ToString() != localIp) continue;
                        string text = (ni.Description + " " + ni.Name).ToLowerInvariant();
                        if (text.Contains("apple mobile device")) return "Wired USB";
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) return "Wi-Fi";
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet) return "Ethernet";
                        return "Network";
                    }
                }
            }
            catch (Exception) { }
            return "Network";
        }
    }
}
