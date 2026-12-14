using System;
using System.Collections.Generic;

namespace TemplateEditor;

internal static class StartupNoticeService
{
	private static readonly HashSet<string> Shown = new(StringComparer.OrdinalIgnoreCase);
	private static void Once(string key, string text, FeedbackSeverity severity)
	{
		lock (Shown) { if (!Shown.Add(key)) return; }
		DialogService.ShowToast(text, "Template Editor", severity);
	}
	public static void MissingConfig() => Once("missing-config", "No template library is configured. Open Templates > Template Settings when you are ready to choose one.", FeedbackSeverity.Warning);
	public static void LoadFailed() => Once("load:" + AddinConfiguration.TemplateConfigFilePath, "The template library could not be loaded. Your configured path has been kept. Use Reload Templates or Template Settings to retry. Details are in the Template Editor log.", FeedbackSeverity.Error);
	public static void MissingRules() => Once("missing-rules", "Association rules are not configured. You can generate them from Template Settings > Associations when the intended map is open.", FeedbackSeverity.Warning);
}
