using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace TemplateEditor.Administration;

internal sealed record BulkAttributeField(string Name, string Alias, int Coverage, int Total)
{
    public string Label => (string.IsNullOrWhiteSpace(Alias) ? Name : Alias) + " (" + Name + ") - " + Coverage + "/" + Total + " definitions";
}

internal sealed class BulkAttributeScope : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;
    public IReadOnlyList<BulkAttributeTarget> Targets { get; }
    public TemplateFieldSchema Schema { get; }
    public TemplateAttributeRow Editor { get; }
    public string Context
    {
        get { var contexts = Targets.Select(target => target.Part.Dataset + " / " + target.Part.SubtypeLayer).Distinct().ToArray(); return Targets.Count + (Targets.Count == 1 ? " definition | " : " definitions | ") + Schema.DataType + "\n" + string.Join("; ", contexts.Take(2)) + (contexts.Length > 2 ? " (+" + (contexts.Length - 2) + " other contexts)" : ""); }
    }
    public string TargetDetails => string.Join("\n", Targets.Select(target => target.Entry.Name + " [entry " + (target.Entry.Index + 1) + "]"));
    public string CurrentSummary { get; }
    private bool _included;
    public bool IsIncluded { get => _included; set { if (_included == value) return; _included = value; PropertyChanged?.Invoke(this, new(nameof(IsIncluded))); } }
    public BulkAttributeScope(IReadOnlyList<BulkAttributeTarget> targets, TemplateFieldSchema schema)
    {
        Targets = targets; Schema = schema;
        var values = new List<JsonElement>(); var present = new List<bool>();
        foreach (var target in targets)
        {
            try { values.Add(TemplateBulkAttributes.Current(target, schema.Name, out bool exists)); present.Add(exists); }
            catch (ArgumentException) { values.Add(JsonSerializer.SerializeToElement<object>(null)); present.Add(false); }
        }
        bool same = values.Select(value => value.GetRawText()).Distinct().Count() == 1 && present.Distinct().Count() == 1;
        JsonElement seed = same && values[0].ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) ? values[0] : JsonSerializer.SerializeToElement<object>(null);
        Editor = new TemplateAttributeRow(schema.Name, seed, schema, strictDomain: true);
        CurrentSummary = !same ? "Mixed defaults. Choose a replacement." : !present[0] ? "Not currently stored" : schema.Choices.FirstOrDefault(choice => choice.Matches(values[0]))?.Label ?? values[0].GetRawText();
        Editor.PropertyChanged += (_, args) => { if (args.PropertyName is nameof(TemplateAttributeRow.Value) or nameof(TemplateAttributeRow.ValueType) or nameof(TemplateAttributeRow.SelectedChoice)) IsIncluded = true; };
    }
}

internal sealed class TemplateBulkAttributeViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;
    public IReadOnlyList<BulkAttributeTarget> Targets { get; }
    public IReadOnlyList<BulkAttributeField> Fields { get; }
    public IReadOnlyList<BulkAttributeScope> Scopes { get; private set; } = Array.Empty<BulkAttributeScope>();
    public string SchemaStatus { get; }
    public object MapContext { get; }
    private BulkAttributeField _field;
    public BulkAttributeField Field { get => _field; set { if (_field == value) return; _field = value; BuildScopes(); Changed(); } }
    public string Coverage => Field == null ? Targets.Count + " unique definitions loaded. Choose a field. Subtype and system fields use Edit Template." :
        Field.Coverage + " of " + Targets.Count + " definitions have an editable field. Missing/read-only fields and unchecked schema groups are listed as skipped in review. Separate inputs mean different types, domains or constraints.";
    public TemplateBulkAttributeViewModel(IReadOnlyList<BulkAttributeTarget> targets, string status, object mapContext = null)
    {
        Targets = targets; SchemaStatus = status; MapContext = mapContext;
        Fields = targets.SelectMany(target => target.Part.FieldSchemas.Values.Where(schema => schema.CanUseAsDefault && !schema.IsSubtype).Select(schema => (target.Entry.Index, Schema: schema)))
            .GroupBy(item => item.Schema.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new BulkAttributeField(group.First().Schema.Name, group.First().Schema.Alias, group.Select(item => item.Index).Distinct().Count(), targets.Count))
            .OrderBy(field => field.Alias ?? field.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private void BuildScopes()
    {
        Scopes = Field == null ? Array.Empty<BulkAttributeScope>() : Targets.Where(target => target.Part.FieldSchemas.TryGetValue(Field.Name, out var schema) && schema.CanUseAsDefault && !schema.IsSubtype)
            .GroupBy(target => TemplateBulkAttributes.SchemaSignature(target.Part.FieldSchemas[Field.Name]))
            .Select(group => new BulkAttributeScope(group.ToArray(), group.First().Part.FieldSchemas[Field.Name])).ToArray();
        Changed(nameof(Scopes)); Changed(nameof(Coverage));
    }
    public IReadOnlyList<BulkAttributeRequest> Requests()
    {
        if (Field == null) throw new ArgumentException("Choose a default attribute after loading checked fields.");
        return Scopes.Where(scope => scope.IsIncluded).SelectMany(scope =>
        {
            var value = scope.Editor.ReadValue();
            if (scope.Editor.HasDomain && scope.Editor.SelectedChoice?.IsLegacy == false) value = scope.Editor.SelectedChoice.Code.Clone();
            string signature = TemplateBulkAttributes.SchemaSignature(scope.Schema);
            return scope.Targets.Select(target => new BulkAttributeRequest(target.Entry.Index, Field.Name, signature, value));
        }).ToArray();
    }
    private void Changed([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new(name));
}
