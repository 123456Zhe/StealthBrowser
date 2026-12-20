using CefSharp;
using StealthBrowser.Config;
using StealthBrowser.Controls;
using StealthBrowser.Managers;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace StealthBrowser.Handlers {

	/// <summary>
	/// Site permission handling (Issue #8).
	///
	/// Nothing sensitive is granted silently any more:
	/// - permissions the app does not support (notifications, geolocation, window
	///   management, protocol handlers, ...) and any unknown permission are denied;
	/// - permissions switched off in <see cref="BrowserConfig"/> are denied;
	/// - everything else (camera, microphone, clipboard, MIDI SysEx, ...) asks the
	///   user per origin: deny / always deny / allow once / always allow.
	///   "Always" answers are stored in data/permissions.json.
	/// A combined request (e.g. camera + microphone) is checked flag by flag: if any
	/// part is denied, the whole request is denied.
	/// </summary>
	internal class PermissionHandler : IPermissionHandler {

		private sealed class Perm {
			public string Key;
			public string Label;
			public Func<bool> Enabled;
		}

		/// <summary>
		/// The only permission prompt types that may be granted at all (after asking).
		/// Every other flag, including ones added by future CEF versions, is denied.
		/// </summary>
		private static readonly Dictionary<PermissionRequestType, Perm> PromptPerms = new Dictionary<PermissionRequestType, Perm> {
			{ PermissionRequestType.CameraStream, new Perm { Key = "camera", Label = "使用摄像头", Enabled = () => BrowserConfig.WebRTC && BrowserConfig.Camera } },
			{ PermissionRequestType.CameraPanTiltZoom, new Perm { Key = "camera-ptz", Label = "控制摄像头（平移/倾斜/缩放）", Enabled = () => BrowserConfig.WebRTC && BrowserConfig.Camera } },
			{ PermissionRequestType.MicStream, new Perm { Key = "microphone", Label = "使用麦克风", Enabled = () => BrowserConfig.WebRTC && BrowserConfig.Microphone } },
			{ PermissionRequestType.Clipboard, new Perm { Key = "clipboard", Label = "读取剪贴板", Enabled = () => BrowserConfig.JavascriptClipboard } },
			{ PermissionRequestType.MidiSysex, new Perm { Key = "midi-sysex", Label = "完全控制 MIDI 设备（SysEx）", Enabled = () => BrowserConfig.WebMidi } },
			{ PermissionRequestType.FileSystemAccess, new Perm { Key = "file-system", Label = "访问本地文件", Enabled = () => BrowserConfig.LocalFiles } },
			{ PermissionRequestType.StorageAccess, new Perm { Key = "storage-access", Label = "在第三方上下文中访问 Cookie/存储", Enabled = () => BrowserConfig.LocalStorage } },
			{ PermissionRequestType.LocalFonts, new Perm { Key = "local-fonts", Label = "读取本机已安装字体列表", Enabled = () => true } },
			{ PermissionRequestType.MultipleDownloads, new Perm { Key = "multiple-downloads", Label = "自动下载多个文件", Enabled = () => true } },
		};

		private static readonly Perm MediaCamera = PromptPerms[PermissionRequestType.CameraStream];
		private static readonly Perm MediaMic = PromptPerms[PermissionRequestType.MicStream];

		private readonly PermissionStore store;

		/// <summary>Open prompts by promptId, so OnDismissPermissionPrompt can cancel them.</summary>
		private readonly ConcurrentDictionary<ulong, PendingPrompt> pending = new ConcurrentDictionary<ulong, PendingPrompt>();

		private sealed class PendingPrompt {
			public IPermissionPromptCallback Callback;
			public PermissionPromptForm Form;
		}

		public PermissionHandler() {
			var path = Path.Combine(ConfigManager.AppDataPath, "permissions.json");
			store = new PermissionStore(path);
		}

		/// <summary>Forgets all remembered per-site decisions.</summary>
		public void ClearSavedDecisions() => store.Clear();

		public int SavedDecisionCount => store.Count;

		void IPermissionHandler.OnDismissPermissionPrompt(IWebBrowser chromiumWebBrowser, IBrowser browser, ulong promptId, PermissionRequestResult result) {
			// the page navigated away / the browser closed: drop our prompt
			if (pending.TryRemove(promptId, out var p)) {
				p.Callback.Dispose();
				var form = p.Form;
				if (form != null) {
					RunOnUi(() => { if (!form.IsDisposed) form.Close(); });
				}
			}
		}

		/// <summary>
		/// getUserMedia(). Only reached because "--enable-media-stream" is no longer
		/// passed to CEF (that switch granted everything without asking).
		/// </summary>
		bool IPermissionHandler.OnRequestMediaAccessPermission(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, string requestingOrigin, MediaAccessPermissionType requestedPermissions, IMediaAccessCallback callback) {

			var perms = new List<Perm>();
			bool unsupported = false;

			if (requestedPermissions.HasFlag(MediaAccessPermissionType.VideoCapture)) perms.Add(MediaCamera);
			if (requestedPermissions.HasFlag(MediaAccessPermissionType.AudioCapture)) perms.Add(MediaMic);
			// screen / tab capture is never granted
			if (requestedPermissions.HasFlag(MediaAccessPermissionType.DesktopAudioCapture)
				|| requestedPermissions.HasFlag(MediaAccessPermissionType.DesktopVideoCapture)) unsupported = true;
			if (requestedPermissions == MediaAccessPermissionType.None) unsupported = true;

			Decide(requestingOrigin, perms, unsupported, null, allowed => {
				try {
					// all-or-nothing: grant exactly what was asked, or nothing
					if (allowed) callback.Continue(requestedPermissions);
					else callback.Cancel();
				} catch (Exception) {
					// browser went away while the prompt was open
				} finally {
					callback.Dispose();
				}
			});
			return true;
		}

		bool IPermissionHandler.OnShowPermissionPrompt(IWebBrowser chromiumWebBrowser, IBrowser browser, ulong promptId, string requestingOrigin, PermissionRequestType requestedPermissions, IPermissionPromptCallback callback) {

			var perms = new List<Perm>();
			bool unsupported = requestedPermissions == PermissionRequestType.None;

			// check flag by flag: a combined request must not fall into a default branch
			ulong remaining = (ulong)requestedPermissions;
			foreach (var kv in PromptPerms) {
				ulong bit = (ulong)kv.Key;
				if ((remaining & bit) != 0) {
					perms.Add(kv.Value);
					remaining &= ~bit;
				}
			}
			// anything left is unsupported/unknown (notifications, geolocation, ...) -> deny
			if (remaining != 0) unsupported = true;

			var entry = new PendingPrompt { Callback = callback };
			pending[promptId] = entry;

			Decide(requestingOrigin, perms, unsupported, entry, allowed => {
				// only answer if CEF has not dismissed the prompt in the meantime
				if (pending.TryRemove(promptId, out var p)) {
					try {
						p.Callback.Continue(allowed ? PermissionRequestResult.Accept : PermissionRequestResult.Deny);
					} catch (Exception) {
					} finally {
						p.Callback.Dispose();
					}
				}
			});

			// returning true means we handle this request (no default CEF UI)
			return true;
		}

		/// <summary>
		/// Resolves a request from config + saved decisions, asking the user if needed.
		/// <paramref name="done"/> is always called exactly once.
		/// </summary>
		private void Decide(string requestingOrigin, List<Perm> perms, bool unsupported, PendingPrompt entry, Action<bool> done) {

			var origin = PermissionStore.NormalizeOrigin(requestingOrigin);

			// deny: unsupported/unknown parts, opaque origins, or a part switched off in config
			if (unsupported || origin == null || perms.Count == 0 || perms.Any(p => !p.Enabled())) {
				done(false);
				return;
			}

			var decisions = perms.Select(p => store.Get(origin, p.Key)).ToList();
			if (decisions.Any(d => d == PermissionDecision.Deny)) {
				done(false);
				return;
			}
			if (decisions.All(d => d == PermissionDecision.Allow)) {
				done(true);
				return;
			}

			// ask the user on the UI thread; never block the CEF thread
			var form = MainForm.Instance;
			if (form == null || form.IsDisposed) {
				done(false);
				return;
			}

			bool started = RunOnUi(() => {
				// prompt may already have been dismissed by CEF before we got here
				if (entry != null && !pending.Values.Contains(entry)) {
					done(false);
					return;
				}

				PermissionPromptAnswer answer = PermissionPromptAnswer.DenyOnce;
				try {
					using (var dlg = new PermissionPromptForm(origin, perms.Select(p => p.Label).ToList())) {
						if (entry != null) entry.Form = dlg;
						dlg.ShowDialog(form);
						answer = dlg.Answer;
						if (entry != null) entry.Form = null;
					}
				} catch (Exception) {
					answer = PermissionPromptAnswer.DenyOnce;
				}

				foreach (var p in perms) {
					switch (answer) {
						case PermissionPromptAnswer.AlwaysAllow: store.Remember(origin, p.Key, PermissionDecision.Allow); break;
						case PermissionPromptAnswer.AlwaysDeny: store.Remember(origin, p.Key, PermissionDecision.Deny); break;
						case PermissionPromptAnswer.AllowOnce: store.AllowOnce(origin, p.Key); break;
					}
				}

				done(answer == PermissionPromptAnswer.AllowOnce || answer == PermissionPromptAnswer.AlwaysAllow);
			}, onFail: () => done(false));

			if (!started) done(false);
		}

		/// <summary>Posts an action to the UI thread. Returns false if that is impossible.</summary>
		private static bool RunOnUi(Action action, Action onFail = null) {
			var form = MainForm.Instance;
			if (form == null || form.IsDisposed || !form.IsHandleCreated) return false;
			try {
				form.BeginInvoke((MethodInvoker)(() => {
					try { action(); } catch (Exception) { onFail?.Invoke(); }
				}));
				return true;
			} catch (Exception) {
				return false;
			}
		}
	}
}
