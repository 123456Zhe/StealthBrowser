using StealthBrowser.Managers;
using Xunit;

namespace StealthBrowser.Tests {

	/// <summary>Issue #7: a stored 0 is a real value, not "unset".</summary>
	public class ConfigValueTests {

		[Fact]
		public void StoredZero_IsReturnedAsZero() {
			Assert.Equal(0, ConfigValue.ToInt(0L, 5));   // Newtonsoft reads JSON integers as long
			Assert.Equal(0, ConfigValue.ToInt(0, 5));
			Assert.Equal(0.0, ConfigValue.ToDouble(0.0, 1.5));
		}

		[Fact]
		public void MissingValue_ReturnsDefault() {
			Assert.Equal(5, ConfigValue.ToInt(null, 5));
			Assert.Equal(1.5, ConfigValue.ToDouble(null, 1.5));
		}

		[Fact]
		public void StoredValues_AreConverted() {
			Assert.Equal(3, ConfigValue.ToInt(3L, 5));
			Assert.Equal(7, ConfigValue.ToInt("7", 5));
			Assert.Equal(-2, ConfigValue.ToInt(-2, 5));
			Assert.Equal(2.5, ConfigValue.ToDouble("2.5", 1.0));
		}

		[Fact]
		public void UnreadableValue_ReturnsDefault() {
			Assert.Equal(5, ConfigValue.ToInt("abc", 5));
			Assert.Equal(5, ConfigValue.ToInt(long.MaxValue, 5));
			Assert.Equal(1.0, ConfigValue.ToDouble("x", 1.0));
		}
	}
}
