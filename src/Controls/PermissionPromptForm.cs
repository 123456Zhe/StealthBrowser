using StealthBrowser.Managers;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace StealthBrowser.Controls {

	public enum PermissionPromptAnswer {
		DenyOnce,
		AllowOnce,
		AlwaysAllow,
		AlwaysDeny,
	}

	/// <summary>
	/// Small modal "site X wants to use Y" dialog (Issue #8).
	/// Closing the window without choosing counts as "deny once".
	/// </summary>
	internal class PermissionPromptForm : Form {

		public PermissionPromptAnswer Answer { get; private set; } = PermissionPromptAnswer.DenyOnce;

		public PermissionPromptForm(string origin, IList<string> permissionLabels) {
			Text = "网站权限请求";
			FormBorderStyle = FormBorderStyle.FixedDialog;
			StartPosition = FormStartPosition.CenterParent;
			MaximizeBox = false;
			MinimizeBox = false;
			ShowInTaskbar = false;
			AutoSize = true;
			AutoSizeMode = AutoSizeMode.GrowAndShrink;
			Padding = new Padding(16);
			Font = new Font("Microsoft YaHei UI", 9F);

			var layout = new FlowLayoutPanel {
				FlowDirection = FlowDirection.TopDown,
				AutoSize = true,
				AutoSizeMode = AutoSizeMode.GrowAndShrink,
				WrapContents = false,
				Dock = DockStyle.Fill,
			};

			var text = origin + " 请求：\r\n";
			foreach (var label in permissionLabels) text += "  · " + label + "\r\n";
			layout.Controls.Add(new Label {
				Text = text,
				AutoSize = true,
				MaximumSize = new Size(460, 0),
				Margin = new Padding(0, 0, 0, 12),
			});

			var buttons = new FlowLayoutPanel {
				FlowDirection = FlowDirection.LeftToRight,
				AutoSize = true,
				AutoSizeMode = AutoSizeMode.GrowAndShrink,
				WrapContents = false,
			};
			var deny = AddButton(buttons, "拒绝", PermissionPromptAnswer.DenyOnce);
			AddButton(buttons, "总是拒绝", PermissionPromptAnswer.AlwaysDeny);
			AddButton(buttons, "允许一次", PermissionPromptAnswer.AllowOnce);
			AddButton(buttons, "总是允许", PermissionPromptAnswer.AlwaysAllow);
			layout.Controls.Add(buttons);

			Controls.Add(layout);

			// safe defaults: Enter / Esc both mean "deny"
			AcceptButton = deny;
			CancelButton = deny;
		}

		private Button AddButton(Control parent, string text, PermissionPromptAnswer answer) {
			var b = new Button { Text = text, AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
			b.Click += (s, e) => {
				Answer = answer;
				DialogResult = DialogResult.OK;
				Close();
			};
			parent.Controls.Add(b);
			return b;
		}

		protected override void OnHandleCreated(EventArgs e) {
			base.OnHandleCreated(e);
			// keep the prompt hidden from screen capture, like the main window
			StealthManager.Apply(Handle);
		}
	}
}
