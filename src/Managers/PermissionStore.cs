using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace StealthBrowser.Managers {

	public enum PermissionDecision {
		/// <summary>No decision yet: the user must be asked.</summary>
		Ask,
		Allow,
		Deny,
	}

	/// <summary>
	/// Per-origin permission decisions (Issue #8).
	///
	/// "Always allow" / "always deny" are persisted to a JSON file in the portable
	/// data folder; "allow once" is kept in memory for a few seconds only, so the
	/// second CEF hook fired for the same getUserMedia() call does not prompt twice.
	///
	/// Free of CEF / WinForms types so it can be unit tested on any platform.
	/// </summary>
	public class PermissionStore {

		/// <summary>How long an "allow once" answer stays valid.</summary>
		public static readonly TimeSpan OnceWindow = TimeSpan.FromSeconds(15);

		private readonly string filePath;
		private readonly object sync = new object();
		private readonly Dictionary<string, PermissionDecision> saved = new Dictionary<string, PermissionDecision>(StringComparer.Ordinal);
		private readonly Dictionary<string, DateTime> once = new Dictionary<string, DateTime>(StringComparer.Ordinal);
		private readonly Func<DateTime> clock;

		public PermissionStore(string filePath, Func<DateTime> clock = null) {
			this.filePath = filePath;
			this.clock = clock ?? (() => DateTime.UtcNow);
			Load();
		}

		/// <summary>
		/// Normalizes a requesting origin to "scheme://host[:port]" (lower case,
		/// default port dropped). Returns null for anything that is not a real
		/// http/https origin (opaque "null" origins, file:, data:, garbage), so
		/// callers can deny those outright.
		/// </summary>
		public static string NormalizeOrigin(string origin) {
			if (string.IsNullOrWhiteSpace(origin)) return null;
			if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri)) return null;
			if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
			if (string.IsNullOrEmpty(uri.Host)) return null;
			var host = uri.IdnHost.ToLowerInvariant();
			if (uri.HostNameType == UriHostNameType.IPv6 && !host.StartsWith("[")) host = "[" + host + "]";
			return uri.IsDefaultPort ? uri.Scheme + "://" + host : uri.Scheme + "://" + host + ":" + uri.Port;
		}

		private static string Key(string origin, string permission) => origin + "|" + permission;

		public PermissionDecision Get(string origin, string permission) {
			var o = NormalizeOrigin(origin);
			if (o == null) return PermissionDecision.Deny;
			var k = Key(o, permission);
			lock (sync) {
				if (saved.TryGetValue(k, out var d)) return d;
				if (once.TryGetValue(k, out var until)) {
					if (clock() <= until) return PermissionDecision.Allow;
					once.Remove(k);
				}
			}
			return PermissionDecision.Ask;
		}

		/// <summary>Remembers an "allow once" answer for <see cref="OnceWindow"/>.</summary>
		public void AllowOnce(string origin, string permission) {
			var o = NormalizeOrigin(origin);
			if (o == null) return;
			lock (sync) {
				once[Key(o, permission)] = clock() + OnceWindow;
			}
		}

		/// <summary>Persists an "always allow" / "always deny" answer.</summary>
		public void Remember(string origin, string permission, PermissionDecision decision) {
			var o = NormalizeOrigin(origin);
			if (o == null) return;
			lock (sync) {
				var k = Key(o, permission);
				once.Remove(k);
				if (decision == PermissionDecision.Ask) saved.Remove(k);
				else saved[k] = decision;
				Save();
			}
		}

		/// <summary>Forgets every saved decision (and any pending "allow once").</summary>
		public void Clear() {
			lock (sync) {
				saved.Clear();
				once.Clear();
				Save();
			}
		}

		public int Count {
			get { lock (sync) return saved.Count; }
		}

		private void Load() {
			if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;
			try {
				var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(filePath));
				if (raw == null) return;
				foreach (var kv in raw) {
					if (Enum.TryParse<PermissionDecision>(kv.Value, true, out var d) && d != PermissionDecision.Ask) {
						saved[kv.Key] = d;
					}
				}
			} catch (Exception) {
				// corrupt file: start empty (everything asks again), never crash
				saved.Clear();
			}
		}

		private void Save() {
			if (string.IsNullOrEmpty(filePath)) return;
			try {
				var raw = new Dictionary<string, string>();
				foreach (var kv in saved) raw[kv.Key] = kv.Value.ToString();
				var json = JsonSerializer.Serialize(raw, new JsonSerializerOptions { WriteIndented = true });
				var tmp = filePath + ".tmp";
				File.WriteAllText(tmp, json);
				if (File.Exists(filePath)) File.Replace(tmp, filePath, null);
				else File.Move(tmp, filePath);
			} catch (Exception) {
				// failing to persist only means the user is asked again next time
			}
		}
	}
}
