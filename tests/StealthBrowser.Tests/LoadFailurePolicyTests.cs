using StealthBrowser.Handlers;
using Xunit;

namespace StealthBrowser.Tests {

	/// <summary>
	/// 回归用例（Issue #3）：主框架内的 404/5xx 子资源不得把整页导航到内部错误页。
	///
	/// CEF 中由主框架发起的 img/script/xhr/favicon 请求上报的 frame 也是主框架
	/// （IsValid && IsMain 都为 true），旧的 frame.IsMain 守卫因此形同虚设。
	/// 只有“主框架 + ResourceType.MainFrame”的文档导航才允许整页跳转。
	/// </summary>
	public class LoadFailurePolicyTests {

		[Fact]
		public void MainFrameNavigation_IsHandled() {
			Assert.True(LoadFailurePolicy.ShouldHandleLoadResult(
				frameIsValid: true,
				frameIsMain: true,
				isMainFrameResource: true));
		}

		[Theory]
		[InlineData("image")]
		[InlineData("script")]
		[InlineData("xhr")]
		[InlineData("favicon")]
		[InlineData("stylesheet")]
		public void MainFrameSubresource_IsNotHandled(string kind) {
			// 子资源：frame 仍是主框架，但 ResourceType 不是 MainFrame
			Assert.False(
				LoadFailurePolicy.ShouldHandleLoadResult(
					frameIsValid: true,
					frameIsMain: true,
					isMainFrameResource: false),
				$"main-frame {kind} 404/5xx 不应劫持整页，页面本身应继续正常显示");
		}

		[Fact]
		public void SubFrameNavigation_IsNotHandled() {
			Assert.False(LoadFailurePolicy.ShouldHandleLoadResult(
				frameIsValid: true,
				frameIsMain: false,
				isMainFrameResource: true));
		}

		[Fact]
		public void InvalidFrame_IsNotHandled() {
			Assert.False(LoadFailurePolicy.ShouldHandleLoadResult(
				frameIsValid: false,
				frameIsMain: true,
				isMainFrameResource: true));
		}
	}
}
