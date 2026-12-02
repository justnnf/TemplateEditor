using System;
using System.Threading.Tasks;
using ArcGIS.Desktop.Framework.Contracts;

namespace TemplateEditor;

internal abstract class TemplateOptionsPage : Page
{
	private TemplateEditorSettings _draft;
	private string _validationMessage;
	private bool _ready;
	protected TemplateEditorSettings Original { get; private set; }

	public TemplateEditorSettings Draft
	{
		get => _draft;
		private set => SetProperty(ref _draft, value, () => Draft);
	}

	public string ValidationMessage
	{
		get => _validationMessage;
		protected set => SetProperty(ref _validationMessage, value, () => ValidationMessage);
	}

	protected override Task InitializeAsync()
	{
		_ready = false;
		Original = AddinConfiguration.Settings.Clone();
		Draft = Original.Clone();
		LoadDraft();
		_ready = true;
		IsModified = false;
		ValidateDraft();
		return Task.CompletedTask;
	}

	protected virtual void LoadDraft() { }

	public void MarkChanged()
	{
		if (!_ready) return;
		IsModified = HasChanges();
		ValidateDraft();
	}

	protected abstract bool HasChanges();

	protected abstract void ValidateDraft();

	protected void SetValidation(string message)
	{
		ValidationMessage = message ?? string.Empty;
		IsValid = string.IsNullOrEmpty(ValidationMessage);
	}

	protected override Task CommitAsync()
	{
		ValidateDraft();
		if (!IsValid)
			throw new InvalidOperationException(ValidationMessage);
		TemplateEditorSettings current = AddinConfiguration.Settings.Clone();
		ApplyDraft(current);
		AddinConfiguration.ApplySettings(current);
		Original = current.Clone();
		IsModified = false;
		return Task.CompletedTask;
	}

	protected abstract void ApplyDraft(TemplateEditorSettings current);
}
