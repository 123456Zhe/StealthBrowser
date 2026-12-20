using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace StealthBrowser.Utils {

	/// <summary>
	/// Safety rules for favicon downloads (Issue #9). Free of CEF / WinForms so it
	/// can be unit tested on any platform.
	/// </summary>
	internal static class FaviconFetchPolicy {

		/// <summary>Hard cap for one icon download (and for a cached icon on disk).</summary>
		public const int MaxIconBytes = 512 * 1024;

		/// <summary>Cap for the whole on-disk favicon cache.</summary>
		public const long MaxDiskCacheBytes = 20L * 1024 * 1024;

		/// <summary>Cap for the number of icons kept in memory.</summary>
		public const int MaxMemoryCacheEntries = 500;

		/// <summary>Maximum redirects followed (each hop is re-checked).</summary>
		public const int MaxRedirects = 3;

		public static bool IsAllowedScheme(Uri uri) {
			return uri != null && uri.IsAbsoluteUri
				&& (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
		}

		public static bool IsSameHost(Uri page, Uri icon) {
			return page != null && icon != null
				&& string.Equals(page.IdnHost, icon.IdnHost, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// True only for globally routable unicast addresses. Loopback, private (RFC1918),
		/// CGNAT, link-local, unique-local, multicast, unspecified and reserved ranges
		/// are rejected, including IPv4 addresses wrapped in IPv6 (mapped / NAT64).
		/// </summary>
		public static bool IsPublicAddress(IPAddress ip) {
			if (ip == null) return false;

			if (ip.AddressFamily == AddressFamily.InterNetworkV6) {
				if (ip.IsIPv4MappedToIPv6) return IsPublicAddress(ip.MapToIPv4());
				byte[] b6 = ip.GetAddressBytes();
				// NAT64 well-known prefix 64:ff9b::/96 -> check the embedded IPv4
				if (b6[0] == 0x00 && b6[1] == 0x64 && b6[2] == 0xff && b6[3] == 0x9b
					&& b6[4] == 0 && b6[5] == 0 && b6[6] == 0 && b6[7] == 0 && b6[8] == 0 && b6[9] == 0 && b6[10] == 0 && b6[11] == 0) {
					return IsPublicAddress(new IPAddress(new[] { b6[12], b6[13], b6[14], b6[15] }));
				}
				if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any)) return false;
				if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return false;
				if ((b6[0] & 0xfe) == 0xfc) return false;               // fc00::/7 unique local
				if (b6[0] == 0x20 && b6[1] == 0x01 && b6[2] == 0x0d && b6[3] == 0xb8) return false; // 2001:db8::/32 documentation
				// IPv4-compatible (deprecated) ::a.b.c.d
				bool allZero = true;
				for (int i = 0; i < 12; i++) if (b6[i] != 0) { allZero = false; break; }
				if (allZero) return false;
				return true;
			}

			if (ip.AddressFamily != AddressFamily.InterNetwork) return false;

			byte[] b = ip.GetAddressBytes();
			if (b[0] == 0) return false;                                  // 0.0.0.0/8
			if (b[0] == 10) return false;                                 // 10/8
			if (b[0] == 127) return false;                                // loopback
			if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false;   // 100.64/10 CGNAT
			if (b[0] == 169 && b[1] == 254) return false;                 // link-local
			if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;    // 172.16/12
			if (b[0] == 192 && b[1] == 168) return false;                 // 192.168/16
			if (b[0] == 192 && b[1] == 0 && b[2] == 0) return false;      // 192.0.0/24
			if (b[0] == 192 && b[1] == 0 && b[2] == 2) return false;      // TEST-NET-1
			if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false;  // benchmarking
			if (b[0] == 198 && b[1] == 51 && b[2] == 100) return false;   // TEST-NET-2
			if (b[0] == 203 && b[1] == 0 && b[2] == 113) return false;    // TEST-NET-3
			if (b[0] >= 224) return false;                                // multicast, reserved, broadcast
			return true;
		}

		/// <summary>
		/// Reads at most <paramref name="maxBytes"/> from the stream. Returns null if the
		/// stream holds more than that (the download is aborted, nothing is kept).
		/// </summary>
		public static async Task<byte[]> ReadCappedAsync(Stream stream, int maxBytes, CancellationToken ct = default) {
			using (var ms = new MemoryStream()) {
				var buffer = new byte[16 * 1024];
				int read;
				while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0) {
					if (ms.Length + read > maxBytes) return null;
					ms.Write(buffer, 0, read);
				}
				return ms.ToArray();
			}
		}
	}
}
