using System;
using System.Collections.Generic;
using System.Linq;
namespace TemplateEditor;
internal static class TemplateDefaultFields
{
	private static readonly HashSet<string> AutomaticFields = new(StringComparer.OrdinalIgnoreCase) { "ASSETGROUP", "ASSETTYPE" };
	public static IEnumerable<string> AutomaticCaptureFields => AutomaticFields;
	public static bool IsAutomaticCaptureField(string name) => AutomaticFields.Contains(name);

	private const string LoadBreakAmpacity = "LOAD_BREAK_AMPACITY";
	public static List<string> Initial() => new($"ALTERNATE_VOLTAGE,BAY_NUMBER,COMPATIBLE_UNIT,conductorsize,conductormaterial,CONFIGURATION,CUBICLE_TYPE,DAVIT_LENGTH,DAVIT_TYPE,depth,devicestatus,diameter,DUCTS,FRAMING_NUMBER,ITEM_NUMBER,{LoadBreakAmpacity},ORIENTATION,class,devicesize,devicetype,foundationtype,gangoperated,height,material,manufacturer,phasesnormal,PHASE_TO_GROUND_VOLTAGE,primaryconnectiontype,secondaryconnectiontype,SCADA_INDICATOR,symbolrotation,voltagegroup,WIRE_GROUP".Split(','));

	internal static void UpgradeInitialCaptureFields(List<string> fields)
	{
		var previousDefaults = Initial().Where(name => name != LoadBreakAmpacity);
		if (fields.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(previousDefaults))
			fields.Add(LoadBreakAmpacity);
	}
	private static readonly HashSet<string> ExcludedFields = new(StringComparer.OrdinalIgnoreCase)
	{
		"OBJECTID", "GLOBALID", "SHAPE", "SHAPE_LENGTH", "SHAPE_AREA", "ASSOCIATIONSTATUS", "ISCONNECTED",
		"SUBNETWORKNAME", "SUPPORTEDSUBNETWORKNAME", "SUPPORTINGSUBNETWORKNAME", "DIRTYAREA", "NETWORKSOURCEID",
		"CREATED_USER", "CREATED_DATE", "LAST_EDITED_USER", "LAST_EDITED_DATE"
	};

	public static bool IsExcluded(string name) => ExcludedFields.Contains(name ?? "");
}
