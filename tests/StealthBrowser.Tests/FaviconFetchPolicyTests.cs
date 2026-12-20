using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using StealthBrowser.Utils;
using Xunit;

namespace StealthBrowser.Tests {

	/// <summary>Issue #9: favicon fetch limits.</summary>
	public class FaviconFetchPolicyTests {

		[Theory]
		[InlineData("127.0.0.1")]
		[InlineData("10.1.2.3")]
		[InlineData("172.16.0.1")]
		[InlineData("172.31.255.255")]
		[InlineData("192.168.1.1")]
		[InlineData("169.254.169.254")]
		[InlineData("100.64.0.1")]
		[InlineData("0.0.0.0")]
		[InlineData("224.0.0.1")]
		[InlineData("255.255.255.255")]
		[InlineData("::1")]
		[InlineData("::")]
		[InlineData("fe80::1")]
		[InlineData("fd00::1")]
		[InlineData("::ffff:192.168.1.1")]
		[InlineData("64:ff9b::a00:1")]
		public void PrivateAddresses_AreRejected(string ip) {
			Assert.False(FaviconFetchPolicy.IsPublicAddress(IPAddress.Parse(ip)));
		}

		[Theory]
		[InlineData("8.8.8.8")]
		[InlineData("172.32.0.1")]
		[InlineData("1.1.1.1")]
		[InlineData("2606:4700:4700::1111")]
		[InlineData("::ffff:8.8.8.8")]
		public void PublicAddresses_AreAllowed(string ip) {
			Assert.True(FaviconFetchPolicy.IsPublicAddress(IPAddress.Parse(ip)));
		}

		[Theory]
		[InlineData("http://a.com/x.ico", true)]
		[InlineData("https://a.com/x.ico", true)]
		[InlineData("file:///C:/x.ico", false)]
		[InlineData("ftp://a.com/x.ico", false)]
		[InlineData("data:image/png;base64,AA==", false)]
		public void OnlyHttpSchemes(string url, bool ok) {
			Assert.Equal(ok, FaviconFetchPolicy.IsAllowedScheme(new Uri(url)));
		}

		[Fact]
		public void SameHost_IsCaseInsensitive_AndIgnoresPath() {
			Assert.True(FaviconFetchPolicy.IsSameHost(new Uri("https://Example.com/a"), new Uri("https://example.com/favicon.ico")));
			Assert.False(FaviconFetchPolicy.IsSameHost(new Uri("https://example.com/"), new Uri("http://192.168.1.1/x.ico")));
		}

		[Fact]
		public async Task ReadCapped_ReturnsData_UnderLimit() {
			var data = new byte[1000];
			var result = await FaviconFetchPolicy.ReadCappedAsync(new MemoryStream(data), 1000);
			Assert.NotNull(result);
			Assert.Equal(1000, result.Length);
		}

		[Fact]
		public async Task ReadCapped_ReturnsNull_OverLimit() {
			var data = new byte[FaviconFetchPolicy.MaxIconBytes + 1];
			Assert.Null(await FaviconFetchPolicy.ReadCappedAsync(new MemoryStream(data), FaviconFetchPolicy.MaxIconBytes));
		}
	}
}
