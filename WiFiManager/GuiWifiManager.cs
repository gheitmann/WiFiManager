using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MediaPortal.GUI.Library;
using MediaPortal.Configuration;
using NativeWifi;
using MediaPortal.Dialogs;
using System.IO;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WiFiManager
{
    [PluginIcons("WiFiManager.WiFiManager.png", "WiFiManager.WiFiManagerDisabled.png")]
    public class GuiWifiManager : GUIWindow, ISetupForm, IShowPlugin
    {
        #region Constants
        public const int WINDOW_ID = 4855;
        public const string FRIENDLY_NAME = "Wifi Manager";
        #endregion

        #region Fields
        int outstandingScans = 0;
        string selectedSSID = null;
        WlanClient wlanClient = null;
        bool useNetsh = false;
        #endregion

        #region Enums
        enum WinProfileAuthenticationEnumeration { open, shared, WPA, WPAPSK, WPA2, WPA2PSK };
        enum WinProfileEncryptionEnumeration { none, WEP, TKIP, AES };
        #endregion

        #region Skin Controls
        [SkinControlAttribute(50)]
        protected GUIFacadeControl GUI_facadeWlans = null;
        [SkinControlAttribute(2)]
        protected GUIButtonControl GUI_btnScan = null;
        [SkinControlAttribute(3)]
        protected GUIButtonControl GUI_btnRefresh = null;
        #endregion

        #region ISetupForm
        string ISetupForm.Author()
        {
            return "offbyone";
        }

        bool ISetupForm.CanEnable()
        {
            return true;
        }

        bool ISetupForm.DefaultEnabled()
        {
            return true;
        }

        string ISetupForm.Description()
        {
            return "This Plugin list available wirelesse networks and allow connecting to one.";
        }

        bool ISetupForm.GetHome(out string strButtonText, out string strButtonImage, out string strButtonImageFocus, out string strPictureImage)
        {
            strButtonText = FRIENDLY_NAME;
            strButtonImage = String.Empty;
            strButtonImageFocus = String.Empty;
            strPictureImage = @"hover_WifiManager.png";
            return true;
        }

        int ISetupForm.GetWindowId()
        {
            return GetID;
        }

        bool ISetupForm.HasSetup()
        {
            return false;
        }

        string ISetupForm.PluginName()
        {
            return "WifiManager";
        }

        void ISetupForm.ShowPlugin()
        {
            
        }
        #endregion

        #region IShowPlugin
        bool IShowPlugin.ShowDefaultHome()
        {
            return false;
        }
        #endregion

        #region GUIWindow overrides
        public override int GetID
        {
            get { return WINDOW_ID; }
            set { base.GetID = value; }
        }

        public override string GetModuleName()
        {
            return FRIENDLY_NAME;
        }

        public override bool Init()
        {
            return Load(GUIGraphicsContext.Skin + @"\WifiManager.xml");
        }

        protected override void OnPageLoad()
        {
            bool nativeOk = false;
            try
            {
                if (wlanClient == null) wlanClient = new WlanClient();
                var interfaces = wlanClient.Interfaces;
                foreach (var nic in interfaces) nic.WlanNotification += new WlanClient.WlanInterface.WlanNotificationEventHandler(nic_WlanNotification);
                FindNetworks();
                Log.Info("WiFiManager: Network scan initialized, {0} interface(s), {1} network(s) listed", interfaces.Length, GUI_facadeWlans.Count);
                nativeOk = true;
                useNetsh = false;
            }
            catch (Exception ex)
            {
                Log.Info("WiFiManager: native WLAN API unavailable ({0}); using netsh fallback", ex.Message);
                wlanClient = null;
                useNetsh = true;
            }
            bool scanBackendOk = nativeOk;
            if (!nativeOk)
            {
                try
                {
                    FindNetworksNetsh();
                    Log.Info("WiFiManager: Network scan initialized (netsh fallback), 1 interface(s), {0} network(s) listed", GUI_facadeWlans.Count);
                    scanBackendOk = true;
                }
                catch (Exception ex)
                {
                    Log.Warn("WiFiManager: netsh fallback failed: {0}", ex.Message);
                }
            }
            GUI_btnScan.IsEnabled = scanBackendOk;
            GUI_btnRefresh.IsEnabled = scanBackendOk;
            GUIPropertyManager.SetProperty("#itemtype", "Networks");
            base.OnPageLoad();
        }

        protected override void OnClicked(int controlId, GUIControl control, MediaPortal.GUI.Library.Action.ActionType actionType)
        {
            if (control == GUI_btnScan)
            {
                if (useNetsh)
                {
                    Log.Info("WiFiManager: Scan requested via netsh");
                    FindNetworks();
                    return;
                }
                outstandingScans = wlanClient.Interfaces.Length;
                Log.Info("WiFiManager: Scan requested on {0} interface(s)", wlanClient.Interfaces.Length);
                GUIWaitCursor.Init(); GUIWaitCursor.Show(); // init and show the wait cursor in MediaPortal
                foreach (WlanClient.WlanInterface wlanIface in wlanClient.Interfaces) wlanIface.Scan();
            }
            else if (control == GUI_btnRefresh)
            {
                FindNetworks();
                GUIControl.FocusControl(GetID, GUI_facadeWlans.GetID);
            }
            else if (control == GUI_facadeWlans)
            {
                GUIDialogMenu dlgWlanOptions = (GUIDialogMenu)GUIWindowManager.GetWindow((int)GUIWindow.Window.WINDOW_DIALOG_MENU);
                if (dlgWlanOptions == null) return;
                if (GUI_facadeWlans.SelectedListItem == null) return;
                string ssid = GUI_facadeWlans.SelectedListItem.Label;
                if (useNetsh)
                {
                    dlgWlanOptions.Reset();
                    dlgWlanOptions.SetHeading(ssid);
                    dlgWlanOptions.Add(new GUIListItem("Connect"));
                    dlgWlanOptions.DoModal(GetID);
                    if (dlgWlanOptions.SelectedLabelText == "Connect")
                    {
                        // Reject SSIDs containing quotes to prevent netsh argument injection.
                        if (ssid != null && ssid.IndexOf('"') >= 0)
                        {
                            Log.Warn("WiFiManager: Refusing netsh connect for SSID containing quotes");
                            ShowMessage("Cannot connect to a WLAN whose SSID contains quotes.", "Wifi Manager Error");
                            return;
                        }
                        Log.Info("WiFiManager: Connecting via netsh to WLAN '{0}'", ssid);
                        string output = RunNetsh(string.Format("wlan connect name=\"{0}\"", ssid));
                        Log.Info("WiFiManager: netsh connect result: {0}", output.Trim());
                        FindNetworks();
                    }
                    return;
                }
                dlgWlanOptions.Reset();
                dlgWlanOptions.SetHeading(ssid);
                WlanClient.WlanInterface nic = (WlanClient.WlanInterface)GUI_facadeWlans.SelectedListItem.TVTag;
                Wlan.WlanAvailableNetwork network = (Wlan.WlanAvailableNetwork)GUI_facadeWlans.SelectedListItem.AlbumInfoTag;
                if ((network.flags & Wlan.WlanAvailableNetworkFlags.Connected) == Wlan.WlanAvailableNetworkFlags.Connected)
                {
                    dlgWlanOptions.Add(new GUIListItem("Disconnect"));
                    if (!string.IsNullOrEmpty(network.profileName)) dlgWlanOptions.Add(new GUIListItem("Save Profile To XML"));
                }
                else
                {
                    dlgWlanOptions.Add(new GUIListItem("Connect"));
                    if (!string.IsNullOrEmpty(network.profileName)) dlgWlanOptions.Add(new GUIListItem("Delete Profile"));
                }
                dlgWlanOptions.DoModal(GetID);
                if (dlgWlanOptions.SelectedId == -1) return;
                if (dlgWlanOptions.SelectedLabelText == "Connect")
                {
                    ConnectNetwork(ssid, nic, network);
                }
                else if (dlgWlanOptions.SelectedLabelText == "Disconnect")
                {
                    Log.Info("WiFiManager: Disconnecting from WLAN '{0}'", ssid);
                    nic.Disconnect();
                }
                else if (dlgWlanOptions.SelectedLabelText == "Delete Profile")
                {
                    Log.Info("WiFiManager: Deleting WLAN Profile '{0}'", network.profileName);
                    nic.DeleteProfile(network.profileName);
                    FindNetworks();
                }
                else if (dlgWlanOptions.SelectedLabelText == "Save Profile To XML")
                {
                    File.WriteAllText(Config.GetFile(Config.Dir.Log, string.Format("{0}#{1}#{2}.xml", network.profileName, network.dot11DefaultAuthAlgorithm.ToString(), network.dot11DefaultCipherAlgorithm.ToString())), nic.GetProfileXml(network.profileName));
                }
            }
            else base.OnClicked(controlId, control, actionType);
        }
        #endregion

        internal static bool GetUserInputString(ref string sString, bool password)
        {
            VirtualKeyboard keyBoard = (VirtualKeyboard)GUIWindowManager.GetWindow((int)GUIWindow.Window.WINDOW_VIRTUAL_KEYBOARD);
            if (keyBoard == null) return false;
            keyBoard.Reset();
            keyBoard.Text = sString;
            keyBoard.Password = password;
            keyBoard.DoModal(GUIWindowManager.ActiveWindow);
            if (keyBoard.IsConfirmed) sString = keyBoard.Text;
            return keyBoard.IsConfirmed;
        }

        internal static void ShowMessage(string message, string header = "Wifi Manager")
        {
            GUIDialogNotify dlg_error = (GUIDialogNotify)GUIWindowManager.GetWindow((int)GUIWindow.Window.WINDOW_DIALOG_NOTIFY);
            if (dlg_error != null)
            {
                dlg_error.Reset();
                dlg_error.SetImage(string.Format(@"{0}\Media\WifiManager\WiFi.png", GUIGraphicsContext.Skin));
                dlg_error.SetHeading(header);
                dlg_error.SetText(message);
                dlg_error.DoModal(GUIWindowManager.ActiveWindow);
            }
        }

        /// <summary>
        /// Converts a 802.11 SSID to a string.
        /// </summary>
        internal static string GetStringForSSID(Wlan.Dot11Ssid ssid)
        {
            return Encoding.ASCII.GetString(ssid.SSID, 0, (int)ssid.SSIDLength);
        }

        void nic_WlanNotification(Wlan.WlanNotificationData notifyData)
        {
            if (notifyData.notificationSource == Wlan.WlanNotificationSource.ACM)
            {
                if (outstandingScans > 0 && (notifyData.notificationCode == (int)NativeWifi.Wlan.WlanNotificationCodeAcm.ScanComplete || notifyData.notificationCode == (int)NativeWifi.Wlan.WlanNotificationCodeAcm.ScanFail))
                {
                    outstandingScans--;
                    if (outstandingScans <= 0)
                    {
                        if (GUIWindowManager.ActiveWindow == GetID)
                        {
                            GUIWindowManager.SendThreadCallback((p1, p2, o) =>
                            {
                                GUIWaitCursor.Hide(); // hide the wait cursor in MediaPortal
                                FindNetworks();
                                GUIControl.FocusControl(GetID, GUI_facadeWlans.GetID);
                                return 0;
                            }, 0, 0, null);
                        }
                    }
                }
                else if (notifyData.notificationCode == (int)NativeWifi.Wlan.WlanNotificationCodeAcm.ConnectionAttemptFail)
                {
                    ShowMessage("Connection failed!", "Wifi Manager Error");
                }
                else if (notifyData.notificationCode == (int)NativeWifi.Wlan.WlanNotificationCodeAcm.ConnectionComplete)
                {
                    string connectedTo = "";
                    try
                    {
                        connectedTo = wlanClient.Interfaces.First(i => i.InterfaceGuid == notifyData.interfaceGuid).CurrentConnection.profileName;
                        connectedTo = " to " + connectedTo;
                    }
                    catch (Exception) { }
                    if (GUIWindowManager.ActiveWindow == GetID)
                    {
                        GUIWindowManager.SendThreadCallback((p1, p2, o) =>
                        {
                            ShowMessage(string.Format("Successfully connected{0}!", connectedTo));
                            FindNetworks();
                            return 0;
                        }, 0, 0, null);
                    }
                }
            }
            else if (notifyData.notificationSource == Wlan.WlanNotificationSource.MSM)
            {
                if (notifyData.notificationCode == (int)Wlan.WlanNotificationCodeMsm.Disconnected)
                {
                    if (GUIWindowManager.ActiveWindow == GetID)
                    {
                        GUIWindowManager.SendThreadCallback((p1, p2, o) =>
                        {
                            ShowMessage("Successfully disconnected!");
                            FindNetworks();
                            return 0;
                        }, 0, 0, null);
                    }
                }
            }
        }

        void FindNetworks()
        {
            if (GUI_facadeWlans == null) return;

            if (useNetsh)
            {
                FindNetworksNetsh();
                return;
            }

            selectedSSID = GUI_facadeWlans.SelectedListItem != null ? GUI_facadeWlans.SelectedListItem.Label : null; // remember the currently selected one
            int selectedIndex = 0; // index to select when the currently selected one is found in the new list
            GUI_facadeWlans.Clear();
            

            foreach (WlanClient.WlanInterface wlanIface in wlanClient.Interfaces)
            {
                Wlan.WlanAvailableNetwork[] networks = wlanIface.GetAvailableNetworkList(0);
                Dictionary<string, List<Wlan.WlanAvailableNetwork>> hashedNetworks = new Dictionary<string, List<Wlan.WlanAvailableNetwork>>();
                foreach (Wlan.WlanAvailableNetwork network in networks)
                {
                    string ssid = GetStringForSSID(network.dot11Ssid);
                    if (!string.IsNullOrEmpty(ssid))
                    {
                        List<Wlan.WlanAvailableNetwork> networksForSSID = null;
                        if (!hashedNetworks.TryGetValue(ssid, out networksForSSID)) hashedNetworks[ssid] = networksForSSID = new List<Wlan.WlanAvailableNetwork>();
                        networksForSSID.Add(network);
                    }
                }
                foreach (List<Wlan.WlanAvailableNetwork> networklist in hashedNetworks.Values.OrderByDescending(v => v.Max(n => n.wlanSignalQuality)))
                {
                    networklist.Sort((n1,n2) => 
                    {
                        int result = ((int)n2.flags).CompareTo((int)n1.flags); // the higher the flags the earlier in the list
                        if (result == 0) result = n2.wlanSignalQuality.CompareTo(n1.wlanSignalQuality); // equal flags -> sort by signal strength descending
                        return result;
                    });
                    Wlan.WlanAvailableNetwork network = networklist[0];
                    if (network.networkConnectable)
                    {
                        GUIListItem item = new GUIListItem(GetStringForSSID(network.dot11Ssid));
                        if (item.Label == selectedSSID) selectedIndex = GUI_facadeWlans.Count;
                        if (item.Label.Length == 0) item.Label = "No SSID";
                        item.Label2 = network.wlanSignalQuality.ToString() + "%";
                        if (network.securityEnabled) item.IconImage = "WifiManager/Secure.png";
                        item.IsPlayed = (network.flags & Wlan.WlanAvailableNetworkFlags.Connected) == Wlan.WlanAvailableNetworkFlags.Connected;
                        if (!item.IsPlayed) item.IsRemote = (network.flags & Wlan.WlanAvailableNetworkFlags.HasProfile) == Wlan.WlanAvailableNetworkFlags.HasProfile;
                        item.AlbumInfoTag = network;
                        item.TVTag = wlanIface;
                        GUI_facadeWlans.Add(item);
                    }
                }
            }

            GUIPropertyManager.SetProperty("#itemcount", GUI_facadeWlans.Count.ToString());
            Log.Info("WiFiManager: Networks found: {0}", GUI_facadeWlans.Count);
            GUI_facadeWlans.SelectedListItemIndex = selectedIndex;
        }

        private class NetshNetwork
        {
            public string Ssid;
            public int Signal;
            public bool Secure;
        }

        private static string RunNetsh(string arguments)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("netsh", arguments);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = System.Text.Encoding.Default;
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    StringBuilder output = new StringBuilder();
                    StringBuilder error = new StringBuilder();
                    p.OutputDataReceived += (sender, e) => { if (e.Data != null) output.AppendLine(e.Data); };
                    p.ErrorDataReceived += (sender, e) => { if (e.Data != null) error.AppendLine(e.Data); };
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(15000))
                    {
                        Log.Warn("WiFiManager: netsh timed out after 15 s; terminating process");
                        try { p.Kill(); }
                        catch (Exception killEx) { Log.Warn("WiFiManager: Failed to kill netsh process: {0}", killEx.Message); }
                        p.WaitForExit(5000);
                        return "ERROR: netsh timed out";
                    }
                    p.WaitForExit();
                    if (error.Length > 0) Log.Warn("WiFiManager: netsh stderr: {0}", error.ToString().Trim());
                    return output.ToString();
                }
            }
            catch (Exception ex)
            {
                return "ERROR: " + ex.Message;
            }
        }

        private static List<NetshNetwork> ParseNetshNetworks(string output)
        {
            List<NetshNetwork> result = new List<NetshNetwork>();
            NetshNetwork current = null;
            foreach (string raw in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                Match m = Regex.Match(raw, @"^\s*SSID\s+\d+\s*:\s*(.*)$");
                if (m.Success)
                {
                    if (current != null) result.Add(current);
                    current = new NetshNetwork { Ssid = m.Groups[1].Value.Trim(), Signal = 0, Secure = false };
                    continue;
                }
                if (current == null) continue;
                Match ms = Regex.Match(raw, @"^\s*(?:Signal|Signalstärke)\s*:\s*(\d+)\s*%");
                if (ms.Success) { int.TryParse(ms.Groups[1].Value, out current.Signal); continue; }
                Match ma = Regex.Match(raw, @"^\s*(?:Authentifizierung|Authentication)\s*:\s*(.+)$");
                if (ma.Success)
                {
                    string auth = ma.Groups[1].Value.Trim();
                    current.Secure = !Regex.IsMatch(auth, @"^(Offen|Open)$", RegexOptions.IgnoreCase);
                }
            }
            if (current != null) result.Add(current);
            return result;
        }

        private static string GetNetshConnectedSsid()
        {
            string output = RunNetsh("wlan show interfaces");
            foreach (string raw in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                Match m = Regex.Match(raw, @"^\s*SSID\s*:\s*(.+)$");
                if (m.Success) return m.Groups[1].Value.Trim();
            }
            return null;
        }

        private void FindNetworksNetsh()
        {
            if (GUI_facadeWlans == null) return;
            selectedSSID = GUI_facadeWlans.SelectedListItem != null ? GUI_facadeWlans.SelectedListItem.Label : null;
            int selectedIndex = 0;
            GUI_facadeWlans.Clear();
            string connectedSsid = GetNetshConnectedSsid();
            string output = RunNetsh("wlan show networks mode=bssid");
            if (output.StartsWith("ERROR:", StringComparison.Ordinal))
                throw new InvalidOperationException(output.Trim());
            List<NetshNetwork> networks = ParseNetshNetworks(output);
            foreach (NetshNetwork net in networks.OrderByDescending(n => n.Signal))
            {
                if (string.IsNullOrEmpty(net.Ssid)) continue;
                GUIListItem item = new GUIListItem(net.Ssid);
                if (item.Label == selectedSSID) selectedIndex = GUI_facadeWlans.Count;
                item.Label2 = net.Signal.ToString() + "%";
                item.IconImage = net.Secure ? "WifiManager/Secure.png" : "WifiManager/WiFi.png";
                item.IsPlayed = !string.IsNullOrEmpty(connectedSsid) && string.Equals(net.Ssid, connectedSsid, StringComparison.OrdinalIgnoreCase);
                GUI_facadeWlans.Add(item);
            }
            GUIPropertyManager.SetProperty("#itemcount", GUI_facadeWlans.Count.ToString());
            Log.Info("WiFiManager: Networks found: {0}", GUI_facadeWlans.Count);
            GUI_facadeWlans.SelectedListItemIndex = selectedIndex;
        }

        void ConnectNetwork(string ssid, WlanClient.WlanInterface nic, Wlan.WlanAvailableNetwork network)
        {
            if (!string.IsNullOrEmpty(network.profileName))
            {
                Log.Info("WiFiManager: Using existing Profile to connect to WLAN '{0}'", ssid);
                bool success = nic.ConnectSynchronously(Wlan.WlanConnectionMode.Profile, Wlan.Dot11BssType.Any, network.profileName, 15000);
                FindNetworks();
            }
            else
            {
                if (network.securityEnabled)
                {
                    string key = "";
                    if (GetUserInputString(ref key, false) && key.Length > 0)
                    {
                        Log.Info("WiFiManager: Building new Profile to connect to WLAN '{0}'", ssid);
                        string profileXml = GetProfileXml(ssid, key, network.dot11DefaultAuthAlgorithm, network.dot11DefaultCipherAlgorithm);
                        if (profileXml != null)
                        {
                            string error = null;
                            try
                            {
                                Wlan.WlanReasonCode reasonCode = nic.SetProfile(Wlan.WlanProfileFlags.User, profileXml, true);
                                if (reasonCode != Wlan.WlanReasonCode.Success) error = reasonCode.ToString();
                            }
                            catch (Exception ex)
                            {
                                error = ex.Message;
                            }
                            if (error == null)
                            {
                                nic.Connect(Wlan.WlanConnectionMode.Profile, Wlan.Dot11BssType.Any, ssid);
                            }
                            else
                            {
                                Log.Warn("WiFiManager: Setting Profile for WLAN '{0}' failed: '{1}'", ssid, error);
                                ShowMessage(error, "Wifi Manager Error");
                            }
                        }
                        else
                        {
                            // don't know how to build profile
                            ShowMessage("Unable to build profile. Connect in Windows and save profile to xml in MP.", "Wifi Manager Error");
                        }
                    }
                }
                else
                {
                    Log.Info("WiFiManager: Connecting to unsecured WLAN '{0}'", ssid);
                    nic.Connect(Wlan.WlanConnectionMode.Auto, Wlan.Dot11BssType.Any, network.dot11Ssid, 0);
                }
            }
        }

        /// <summary>
        /// Create a valid Profile xml according to: http://msdn.microsoft.com/en-us/library/ms707381(v=VS.85).aspx
        /// </summary>
        /// <param name="ssid"></param>
        /// <param name="key"></param>
        /// <param name="authAlg"></param>
        /// <param name="encAlg"></param>
        /// <returns></returns>
        string GetProfileXml(string ssid, string key, Wlan.Dot11AuthAlgorithm authAlg, Wlan.Dot11CipherAlgorithm encAlg)
        {
            WinProfileAuthenticationEnumeration? auth = null;
            WinProfileEncryptionEnumeration? enc = null;
            switch (authAlg)
            {
                case Wlan.Dot11AuthAlgorithm.IEEE80211_SharedKey:
                    auth = WinProfileAuthenticationEnumeration.open;
                    enc = WinProfileEncryptionEnumeration.WEP;
                    break;
                case Wlan.Dot11AuthAlgorithm.WPA_PSK:
                    auth = WinProfileAuthenticationEnumeration.WPAPSK;
                    break;
                case Wlan.Dot11AuthAlgorithm.RSNA_PSK:
                    auth = WinProfileAuthenticationEnumeration.WPA2PSK;
                    break;
            }
            switch (encAlg)
            {
                case Wlan.Dot11CipherAlgorithm.TKIP:
                    enc = WinProfileEncryptionEnumeration.TKIP;
                    break;
                case Wlan.Dot11CipherAlgorithm.CCMP:
                    enc = WinProfileEncryptionEnumeration.AES;
                    break;
            }

            if (enc == null || auth == null)
            {
                Log.Warn("WiFiManager: No known Mapping to create Profile '{0}' for AuthAlg: '{1}' and CipherAlg: '{2}'", ssid, authAlg.ToString(), encAlg.ToString());
                return null;
            }

            return string.Format(@"<?xml version=""1.0""?>
<WLANProfile xmlns=""http://www.microsoft.com/networking/WLAN/profile/v1"">
	<name>{0}</name>
	<SSIDConfig>
		<SSID>
			<name>{0}</name>
		</SSID>
	</SSIDConfig>
	<connectionType>ESS</connectionType>
	<connectionMode>auto</connectionMode>
	<MSM>
		<security>
			<authEncryption>
				<authentication>{2}</authentication>
				<encryption>{3}</encryption>
				<useOneX>false</useOneX>
			</authEncryption>
			<sharedKey>
				<keyType>passPhrase</keyType>
				<protected>false</protected>
				<keyMaterial>{1}</keyMaterial>
			</sharedKey>
		</security>
	</MSM>
</WLANProfile>", ssid, key, auth.ToString(), enc.ToString());
        }
    }
}
