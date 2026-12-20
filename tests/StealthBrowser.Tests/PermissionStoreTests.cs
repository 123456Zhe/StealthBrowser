using System;
using System.IO;
using StealthBrowser.Managers;
using Xunit;

namespace StealthBrowser.Tests {

	/// <summary>Issue #8: per-origin permission decisions.</summary>
	public class PermissionStoreTests : IDisposable {

		private readonly string dir = Path.Combine(Path.GetTempPath(), "sb-perm-" + Guid.NewGuid().ToString("N"));
		private string FilePath => Path.Combine(dir, "permissions.json");

		public PermissionStoreTests() { Directory.CreateDirectory(dir); }
		public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

		[Theory]
		[InlineData("https://Example.com", "https://example.com")]
		[InlineData("https://example.com:443/", "https://example.com")]
		[InlineData("http://example.com:8080", "http://example.com:8080")]
		[InlineData("https://example.com/path?q=1", "https://example.com")]
		public void NormalizeOrigin_Works(string input, string expected) {
			Assert.Equal(expected, PermissionStore.NormalizeOrigin(input));
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("null")]
		[InlineData("file:///C:/x.html")]
		[InlineData("data:text/html,hi")]
		[InlineData("stealthbrowser://storage")]
		public void NonWebOrigins_AreDenied(string origin) {
			Assert.Null(PermissionStore.NormalizeOrigin(origin));
			var store = new PermissionStore(FilePath);
			Assert.Equal(PermissionDecision.Deny, store.Get(origin, "camera"));
		}

		[Fact]
		public void Default_IsAsk_NotAllow() {
			var store = new PermissionStore(FilePath);
			Assert.Equal(PermissionDecision.Ask, store.Get("https://example.com", "camera"));
		}

		[Fact]
		public void RememberedDecisions_ArePerOriginAndPermission_AndPersist() {
			var store = new PermissionStore(FilePath);
			store.Remember("https://meet.example.com", "camera", PermissionDecision.Allow);
			store.Remember("https://evil.example", "microphone", PermissionDecision.Deny);

			var reloaded = new PermissionStore(FilePath);
			Assert.Equal(PermissionDecision.Allow, reloaded.Get("https://meet.example.com/room", "camera"));
			Assert.Equal(PermissionDecision.Ask, reloaded.Get("https://meet.example.com", "microphone"));
			Assert.Equal(PermissionDecision.Ask, reloaded.Get("http://meet.example.com", "camera"));
			Assert.Equal(PermissionDecision.Deny, reloaded.Get("https://evil.example", "microphone"));
			Assert.Equal(2, reloaded.Count);
		}

		[Fact]
		public void AllowOnce_Expires_AndIsNotPersisted() {
			var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
			var store = new PermissionStore(FilePath, () => now);
			store.AllowOnce("https://example.com", "camera");
			Assert.Equal(PermissionDecision.Allow, store.Get("https://example.com", "camera"));

			Assert.Equal(PermissionDecision.Ask, new PermissionStore(FilePath).Get("https://example.com", "camera"));

			now += PermissionStore.OnceWindow + TimeSpan.FromSeconds(1);
			Assert.Equal(PermissionDecision.Ask, store.Get("https://example.com", "camera"));
		}

		[Fact]
		public void Clear_ForgetsEverything() {
			var store = new PermissionStore(FilePath);
			store.Remember("https://example.com", "camera", PermissionDecision.Allow);
			store.Clear();
			Assert.Equal(PermissionDecision.Ask, new PermissionStore(FilePath).Get("https://example.com", "camera"));
		}

		[Fact]
		public void CorruptFile_StartsEmpty() {
			File.WriteAllText(FilePath, "{ not json");
			var store = new PermissionStore(FilePath);
			Assert.Equal(PermissionDecision.Ask, store.Get("https://example.com", "camera"));
		}
	}
}
