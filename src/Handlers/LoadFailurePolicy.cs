namespace StealthBrowser.Handlers {

	/// <summary>
	/// Decision logic that turns a completed resource load into an internal
	/// error page. Deliberately free of CEF types so it can be unit tested
	/// without a running Chromium: callers pass in the two facts that matter.
	///
	/// 背景（Issue #3）：CEF 里主框架加载的子资源（img/script/xhr/favicon）上报的
	/// frame 同样是主框架（IsMain == true），所以只用 frame.IsMain 拦不住子资源的
	/// 404/5xx，整页仍会被内部错误页劫持。只有“主框架 + 主框架文档请求”才允许
	/// 整页跳转。
	/// </summary>
	internal static class LoadFailurePolicy {

		/// <summary>
		/// Returns true only when the completed load is the top level document itself.
		/// Any other load (subresource, favicon, xhr, iframe, invalid/closed frame)
		/// must be left to the page.
		/// </summary>
		/// <param name="frameIsValid">frame.IsValid</param>
		/// <param name="frameIsMain">frame.IsMain</param>
		/// <param name="isMainFrameResource">request.ResourceType == ResourceType.MainFrame</param>
		public static bool ShouldHandleLoadResult(bool frameIsValid, bool frameIsMain, bool isMainFrameResource) {
			return frameIsValid && frameIsMain && isMainFrameResource;
		}
	}
}
