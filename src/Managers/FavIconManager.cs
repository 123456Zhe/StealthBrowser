using CefSharp;
using CefSharp.WinForms;
using StealthBrowser.Utils;
using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Policy;
using System.Text.RegularExpressions;
using StealthBrowser.Config;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Shapes;
using static System.Windows.Forms.DataFormats;
using Path = System.IO.Path;

namespace StealthBrowser.Managers {
	 
	/// <summary>
	/// Downloads and caches favicons for any given URL.
	/// 
	/// The first time it will be slow as we have to:
	/// 1. Check if the website has a favicon at the default path.
	/// 2. Parse the HTML and look for 'link' tags that might link to an icon.
	/// 3. Download the icon and store the bitmap file data.
	/// 
	/// We use byte[] for cache storage instead of Bitmap,
	/// because storing as Bitmap causes a lot of GDI errors during rendering.
	/// </summary>
	internal static class FavIconManager {

		/// <summary>
		/// Callback to parent.
		/// </summary>
		public static Action<ChromiumWebBrowser, byte[]> OnLoaded;

		/// <summary>
		/// Thread-safe cache with concurrent dictionary
		/// </summary>
		private static readonly ConcurrentDictionary<string, byte[]> FaviconCache = new ConcurrentDictionary<string, byte[]>();

		/// <summary>
		/// Request option: when true the connection must go to a public address
		/// (checked at connect time, so DNS rebinding cannot slip through).
		/// </summary>
		private static readonly HttpRequestOptionsKey<bool> RequirePublicKey = new HttpRequestOptionsKey<bool>("StealthBrowser.RequirePublic");

		/// <summary>
		///  Reuse HttpClient for better performance. Issue #9: it follows the browser's
		///  proxy mode, never follows redirects on its own and checks every connection.
		/// </summary>
		private static readonly Lazy<HttpClient> httpClient = new Lazy<HttpClient>(CreateHttpClient);

		private static readonly object DiskCacheLock = new object();


		public static void Init() {
			Path.Combine(ConfigManager.AppDataPath, "FavIcons").EnsureFolderExists();
		}

		private static string GetIconPath(string domain) {
			var cleanDomain = domain.RemovePrefix("www.").Replace(".", "_");
			return Path.Combine(ConfigManager.AppDataPath, "FavIcons\\" + cleanDomain + ".ico");
		}

		private static void NotifyLoaded(ChromiumWebBrowser browser, byte[] icon) {
			try {
				OnLoaded?.Invoke(browser, icon);
			}
			catch (Exception) {
				// never let a UI callback error escape an async void method
			}
		}

		public static async void LoadFavicon(ChromiumWebBrowser browser, bool readCacheOnly) {

			// Issue #9: async void -> any exception here would crash the process,
			// so everything is guarded. Non-http(s) pages (about:, internal pages,
			// file:, data:) have no favicon to fetch.
			try {
				if (browser is null || browser.IsDisposed || browser.Disposing) return;
				if (!Uri.TryCreate(browser.Address, UriKind.Absolute, out var uri) || !FaviconFetchPolicy.IsAllowedScheme(uri)) return;
				var domain = uri.Host;
				if (string.IsNullOrEmpty(domain)) return;

				//--------------------------------------------------------------
				// 1. Check in-mem cache first
				if (FaviconCache.TryGetValue(domain, out byte[] cachedIcon)) {
					NotifyLoaded(browser, cachedIcon);
					return;
				}

				//--------------------------------------------------------------
				// 2. Check on-disk cache second

				var path = GetIconPath(domain);
				if (File.Exists(path)) {
					if (new FileInfo(path).Length <= FaviconFetchPolicy.MaxIconBytes) {
						var diskIcon = await File.ReadAllBytesAsync(path);
						StoreFavicon(domain, diskIcon, false);
						NotifyLoaded(browser, diskIcon);
						return;
					}
					// oversized leftover from an older version: drop it
					TryDelete(path);
				}

				byte[] iconBitmap = null;

				if (readCacheOnly) return;

				//--------------------------------------------------------------
				// 3. Try the standard favicon paths first (same host as the page)
				iconBitmap = await TryGetFaviconFromUrl(new Uri($"{uri.Scheme}://{uri.Authority}/favicon.ico"), uri);
				if (iconBitmap == null) {
					iconBitmap = await TryGetFaviconFromUrl(new Uri($"{uri.Scheme}://{uri.Authority}/favicon.png"), uri);
				}
				if (iconBitmap != null) {
					//Console.WriteLine("Favicon loaded from default path.");
					StoreFavicon(domain, iconBitmap, true);
					NotifyLoaded(browser, iconBitmap);
					return;
				}

				//--------------------------------------------------------------
				// 4. Check in-mem cache again
				if (FaviconCache.TryGetValue(domain, out byte[] cachedIcon2)) {
					NotifyLoaded(browser, cachedIcon2);
					return;
				}

				//--------------------------------------------------------------
				// 5. Search for the link tag on the page for the icon path
				if (browser is null || browser.IsDisposed || browser.Disposing) //because its async..
					return;

				var result = await browser.EvaluateScriptAsync(FavIconJS);
				if (result.Success && result.Result is string iconHref && !string.IsNullOrWhiteSpace(iconHref)) {
					if (Uri.TryCreate(uri, iconHref, out var iconUri)) {
						// the page controls this URL: TryGetFaviconFromUrl only fetches it if it
						// is http(s) and either on the page's own host or on a public address
						iconBitmap = await TryGetFaviconFromUrl(iconUri, uri);
						if (iconBitmap != null) {
							//Console.WriteLine("Favicon loaded from <link> tag.");
							StoreFavicon(domain, iconBitmap, true);
							NotifyLoaded(browser, iconBitmap);
							return;
						}
					}
				}


				// NOT FOUND!
				//if you dont do this,  there is residue favicon from previous Website.
				NotifyLoaded(browser, null);
			}
			catch (Exception) {
				//Console.WriteLine($"Error in favicon retrieval process: {ex.Message}");
			}
		}

		/// <summary>
		/// Helper method to download the favicon bitmap from any favicon URL.
		/// Issue #9: http(s) only, size-capped, redirects re-checked hop by hop, and a
		/// URL on another host than the page must resolve to a public address
		/// (no loopback / LAN probing through the favicon fetcher).
		/// </summary>
		private static async Task<byte[]> TryGetFaviconFromUrl(Uri iconUri, Uri pageUri) {
			try {
				var current = iconUri;
				for (int hop = 0; hop <= FaviconFetchPolicy.MaxRedirects; hop++) {

					if (!FaviconFetchPolicy.IsAllowedScheme(current)) return null;

					bool requirePublic = !FaviconFetchPolicy.IsSameHost(pageUri, current);
					if (requirePublic && !await ResolvesToPublicAddressAsync(current.IdnHost)) return null;

					using (var request = new HttpRequestMessage(HttpMethod.Get, current)) {
						request.Options.Set(RequirePublicKey, requirePublic);

						using (var response = await httpClient.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead)) {

							int status = (int)response.StatusCode;
							if (status >= 300 && status < 400) {
								var location = response.Headers.Location;
								if (location == null) return null;
								current = location.IsAbsoluteUri ? location : new Uri(current, location);
								continue;
							}

							if (!response.IsSuccessStatusCode) return null;

							var mediaType = response.Content.Headers.ContentType?.MediaType;
							if (mediaType == null || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) {
								// non image returned!!
								return null;
							}

							var length = response.Content.Headers.ContentLength;
							if (length.HasValue && length.Value > FaviconFetchPolicy.MaxIconBytes) return null;

							using (var stream = await response.Content.ReadAsStreamAsync()) {
								var data = await FaviconFetchPolicy.ReadCappedAsync(stream, FaviconFetchPolicy.MaxIconBytes);
								return (data != null && data.Length > 0) ? data : null;
							}
						}
					}
				}
			}
			catch (Exception) {
				//Console.WriteLine($"HTTP error for {iconUrl}: {ex.Message}");
			}
			return null;
		}

		/// <summary>
		/// True if the host is a public IP literal, or a name whose every DNS answer is public.
		/// </summary>
		private static async Task<bool> ResolvesToPublicAddressAsync(string host) {
			if (string.IsNullOrEmpty(host)) return false;
			if (IPAddress.TryParse(host.Trim('[', ']'), out var literal)) return FaviconFetchPolicy.IsPublicAddress(literal);
			if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
				|| host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return false;
			try {
				var addresses = await Dns.GetHostAddressesAsync(host);
				return addresses.Length > 0 && addresses.All(FaviconFetchPolicy.IsPublicAddress);
			}
			catch (Exception) {
				return false;
			}
		}

		/// <summary>
		/// Builds the favicon HttpClient with the same proxy mode as the browser
		/// (BrowserConfig.currentProxyMode), no automatic redirects, and a connect-time
		/// address check for requests that must only reach public addresses.
		/// </summary>
		private static HttpClient CreateHttpClient() {
			var handler = new SocketsHttpHandler {
				AllowAutoRedirect = false,
				ConnectTimeout = TimeSpan.FromSeconds(5),
				MaxResponseHeadersLength = 64, // KB
				AutomaticDecompression = DecompressionMethods.None,
			};

			switch (BrowserConfig.currentProxyMode) {
				case BrowserConfig.ProxyMode.NoProxy:
					handler.UseProxy = false;
					break;
				case BrowserConfig.ProxyMode.CustomProxy:
					var proxy = new WebProxy(new Uri("http://" + BrowserConfig.ProxyIP + ":" + BrowserConfig.ProxyPort)) {
						BypassProxyOnLocal = false,
						BypassList = ToBypassRegexes(BrowserConfig.ProxyBypassList),
					};
					if (!string.IsNullOrEmpty(BrowserConfig.ProxyUsername)) {
						proxy.Credentials = new NetworkCredential(BrowserConfig.ProxyUsername, BrowserConfig.ProxyPassword);
					}
					handler.Proxy = proxy;
					handler.UseProxy = true;
					break;
				default:
					// AutoDetect = system proxy, same as CEF's default
					handler.UseProxy = true;
					break;
			}

			handler.ConnectCallback = async (context, ct) => {
				var endPoint = context.DnsEndPoint;
				var requestUri = context.InitialRequestMessage?.RequestUri;
				bool requirePublic = context.InitialRequestMessage != null
					&& context.InitialRequestMessage.Options.TryGetValue(RequirePublicKey, out var rp) && rp;
				// a connection to a proxy is not a connection to the target: only enforce
				// the check when we connect to the requested host directly
				bool direct = requestUri != null && string.Equals(endPoint.Host, requestUri.IdnHost, StringComparison.OrdinalIgnoreCase);

				IPAddress[] addresses = IPAddress.TryParse(endPoint.Host.Trim('[', ']'), out var literal)
					? new[] { literal }
					: await Dns.GetHostAddressesAsync(endPoint.Host, ct);

				if (requirePublic && direct) {
					addresses = addresses.Where(FaviconFetchPolicy.IsPublicAddress).ToArray();
				}
				if (addresses.Length == 0) {
					throw new HttpRequestException("favicon: no allowed address for " + endPoint.Host);
				}

				var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
				try {
					await socket.ConnectAsync(addresses, endPoint.Port, ct);
					return new NetworkStream(socket, ownsSocket: true);
				}
				catch {
					socket.Dispose();
					throw;
				}
			};

			return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
		}

		/// <summary>
		/// CEF-style bypass list ("*.example.com;10.*") -> WebProxy regex list.
		/// </summary>
		private static string[] ToBypassRegexes(string list) {
			if (string.IsNullOrWhiteSpace(list)) return Array.Empty<string>();
			return list.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
				.Select(x => x.Trim())
				.Where(x => x.Length > 0)
				.Select(x => "^" + Regex.Escape(x).Replace("\\*", ".*") + "$")
				.ToArray();
		}

		/// <summary>
		/// Helper method to safely store favicon in cache, using thread-safe code to prevent GDI errors.
		/// Issue #9: memory and disk caches are bounded.
		/// </summary>
		private static void StoreFavicon(string domain, byte[] icon, bool saveToDisk) {
			if (icon == null || icon.Length == 0 || icon.Length > FaviconFetchPolicy.MaxIconBytes) return;

			if (FaviconCache.Count >= FaviconFetchPolicy.MaxMemoryCacheEntries && !FaviconCache.ContainsKey(domain)) {
				// simple bound: start over rather than grow forever
				FaviconCache.Clear();
			}
			FaviconCache[domain] = icon;

			if (saveToDisk) {
				Task.Run(() => {
					try {
						lock (DiskCacheLock) {
							File.WriteAllBytes(GetIconPath(domain), icon);
							TrimDiskCache();
						}
					}
					catch (Exception) {
						// cache write failure is harmless
					}
				});
			}
		}

		/// <summary>
		/// Deletes the oldest cached icons until the folder is under MaxDiskCacheBytes.
		/// </summary>
		private static void TrimDiskCache() {
			var dir = new DirectoryInfo(Path.Combine(ConfigManager.AppDataPath, "FavIcons"));
			if (!dir.Exists) return;
			var files = dir.GetFiles("*.ico").OrderBy(f => f.LastWriteTimeUtc).ToList();
			long total = files.Sum(f => f.Length);
			foreach (var f in files) {
				if (total <= FaviconFetchPolicy.MaxDiskCacheBytes) break;
				total -= f.Length;
				TryDelete(f.FullName);
			}
		}

		private static void TryDelete(string path) {
			try { File.Delete(path); } catch (Exception) { }
		}


		/// <summary>
		/// JS script to search for HTML `link` tags on the loaded webpage, in order of preference.
		/// </summary>
		private static string FavIconJS = @"
            (function() {
                // Order of preference for rel attributes (most common first)
                var relPreference = ['icon', 'shortcut icon', 'apple-touch-icon', 'apple-touch-icon-precomposed'];
                var links = document.getElementsByTagName('link');
                    
                // First pass: try to find icons in preference order
                for (var p = 0; p < relPreference.length; p++) {
                    var preferredRel = relPreference[p];
                    for (var i = 0; i < links.length; i++) {
                        var rel = links[i].rel.toLowerCase();
                        if (rel === preferredRel && links[i].href) {
							var iconUrl = links[i].href;
							if (iconUrl.indexOf('.svg') == -1){
								return iconUrl;
							}
                        }
                    }
                }
                    
                // Second pass: any icon-like rel as a fallback
                for (var i = 0; i < links.length; i++) {
                    var rel = links[i].rel.toLowerCase();
                    if ((rel.indexOf('icon') !== -1) && links[i].href) {
						var iconUrl = links[i].href;
						if (iconUrl.indexOf('.svg') == -1){
							return iconUrl;
						}
                    }
                }
                    
                return null;
            })()
        ";

	}

	public static class ImageExtensions
	{
		public static byte[] ToByteArray(this Image image) => ToByteArray(image, ImageFormat.Png);

		public static byte[] ToByteArray(this Image image, ImageFormat format)
		{
			using (MemoryStream ms = new MemoryStream())
			{
				image.Save(ms, format);
				return ms.ToArray();
			}
		}
	}

}
