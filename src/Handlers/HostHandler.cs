using System;
using CefSharp.WinForms;
using Newtonsoft.Json;
using StealthBrowser.Config;
using StealthBrowser.Managers;

namespace StealthBrowser.Handlers {

	/// <summary>
	/// functions in this class are accessible by JS using the code `host.X()`
	/// One instance per tab, capturing that tab's browser: every method first
	/// checks the tab is still showing an internal page, so a binding that
	/// survives navigation to an external site cannot be used from there.
	/// </summary>
	internal class HostHandler {
		MainForm myForm;
		ChromiumWebBrowser myBrowser;

		public HostHandler(MainForm form, ChromiumWebBrowser browser) {
			myForm = form;
			myBrowser = browser;
		}

		private bool IsInternalPage() {
			string address = myBrowser?.Address;
			return !string.IsNullOrEmpty(address)
				&& address.StartsWith(BrowserConfig.InternalScheme + ":", StringComparison.OrdinalIgnoreCase);
		}

		public void addNewBrowserTab(string url, bool focusNewTab = true) {
			if (!IsInternalPage()) return;
			myForm.AddNewBrowserTab(url, focusNewTab);
		}
		public string getDownloads() {
			if (!IsInternalPage()) return "[]";
			lock (DownloadManager.Downloads) {
				var json = JsonConvert.SerializeObject(DownloadManager.Downloads.Values);
				return json;
			}
		}

		public bool cancelDownload(int downloadId) {
			if (!IsInternalPage()) return false;
			DownloadManager.Cancel(downloadId);
			return true;
		}
		public void refreshActiveTab() {
			if (!IsInternalPage()) return;
			myForm.RefreshActiveTab();
		}
	}

}
