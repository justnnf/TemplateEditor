using System;
using System.Collections.Generic;
namespace TemplateEditor;
internal static class TemplateDefaultFields
{
	public static List<string> Initial() => new("ALTERNATE_VOLTAGE,BAY_NUMBER,COMPATIBLE_UNIT,conductorsize,conductormaterial,CONFIGURATION,CUBICLE_TYPE,DAVIT_LENGTH,DAVIT_TYPE,depth,devicestatus,diameter,DUCTS,FRAMING_NUMBER,ITEM_NUMBER,ORIENTATION,class,devicesize,devicetype,foundationtype,gangoperated,height,material,manufacturer,phasesnormal,PHASE_TO_GROUND_VOLTAGE,primaryconnectiontype,secondaryconnectiontype,SCADA_INDICATOR,symbolrotation,voltagegroup,WIRE_GROUP".Split(','));
	private static readonly HashSet<string> ExcludedFields = new(StringComparer.OrdinalIgnoreCase)
	{
		"OBJECTID", "GLOBALID", "SHAPE", "SHAPE_LENGTH", "SHAPE_AREA", "ASSOCIATIONSTATUS", "ISCONNECTED",
		"SUBNETWORKNAME", "SUPPORTEDSUBNETWORKNAME", "SUPPORTINGSUBNETWORKNAME", "DIRTYAREA", "NETWORKSOURCEID",
		"CREATED_USER", "CREATED_DATE", "LAST_EDITED_USER", "LAST_EDITED_DATE"
	};

	public static bool IsExcluded(string name) => ExcludedFields.Contains(name ?? "");
}
