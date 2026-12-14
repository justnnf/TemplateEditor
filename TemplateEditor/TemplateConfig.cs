using System.Collections.Generic;

namespace TemplateEditor;

public class TemplateConfig
{
#if TEMPLATE_ADMINISTRATION
	[System.Text.Json.Serialization.JsonIgnore]
	internal Administration.TemplateLibraryBrowseCatalog BrowseCatalog { get; set; }
#endif
	public List<SimpleTemplate> SimpleTemplates { get; set; }

	public List<GroupTemplate> GroupTemplates { get; set; }
}
