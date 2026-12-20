using System;
using System.Globalization;

namespace StealthBrowser.Managers {

	/// <summary>
	/// Pure conversion helpers for values read from settings.json.
	/// Kept free of CEF / WinForms so they can be unit tested on any platform.
	///
	/// Issue #7: a stored 0 is a real value, not "unset". "Unset" means the key
	/// does not exist (or holds null / something that cannot be converted).
	/// </summary>
	internal static class ConfigValue {

		public static int ToInt(object value, int defaultVal) {
			if (value == null) return defaultVal;
			try {
				return Convert.ToInt32(value, CultureInfo.InvariantCulture);
			} catch (Exception e) when (e is FormatException || e is InvalidCastException || e is OverflowException) {
				return defaultVal;
			}
		}

		public static double ToDouble(object value, double defaultVal) {
			if (value == null) return defaultVal;
			try {
				return Convert.ToDouble(value, CultureInfo.InvariantCulture);
			} catch (Exception e) when (e is FormatException || e is InvalidCastException || e is OverflowException) {
				return defaultVal;
			}
		}
	}
}
