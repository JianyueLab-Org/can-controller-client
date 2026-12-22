using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using System.IO;

namespace vatsys;

public static class Labels
{
	public enum LabelTypes
	{
		Normal,
		Extended,
		Limited,
		Quicktag,
		GroundAir,
		GroundLimited,
		GroundDeparture,
		GroundArrival
	}

	public enum LabelItemTypes
	{
		UNKNOWN = -1,
		LABEL_ITEM_CPROMPT = 0,
		LABEL_ITEM_RWY = 1,
		LABEL_ITEM_WARNING = 2,
		LABEL_ITEM_EMERG = 3,
		LABEL_ITEM_ACID = 4,
		LABEL_ITEM_CPDLC = 5,
		LABEL_ITEM_WAKETURBCAT = 6,
		LABEL_ITEM_FIELD18RMK = 7,
		LABEL_ITEM_LEVEL = 8,
		LABEL_ITEM_VERTICALINDICATOR = 9,
		LABEL_ITEM_CFL = 10,
		LABEL_ITEM_FRULES = 11,
		LABEL_ITEM_GROUNDSPEED = 12,
		LABEL_ITEM_ADSBINDICATOR = 13,
		LABEL_ITEM_ADES = 14,
		LABEL_ITEM_ATYPE = 15,
		LABEL_ITEM_WXDEV_L = 16,
		LABEL_ITEM_CFL_LOWER = 17,
		LABEL_ITEM_WXDEV_R = 18,
		LABEL_ITEM_OPDATA = 19,
		LABEL_ITEM_NEXT_FIX = 22,
		LABEL_ITEM_NEXT_FIX_2 = 23,
		LABEL_ITEM_PBN_CAP = 24,
		LABEL_ITEM_ASMGCS_STATUS = 25,
		LABEL_ITEM_RADAR_SENSORS = 26,
		LABEL_ITEM_ADEP = 27,
		LABEL_ITEM_GATEN = 28,
		LABEL_ITEM_ASMGCS_MOVEMENT_CAT = 29,
		LABEL_ITEM_ASMGCS_CFL = 30,
		LABEL_ITEM_SID = 31,
		LABEL_ITEM_ASMGCS_HEIGHT = 32,
		LABEL_ITEM_CPDLC_MESSAGE = 33,
		LABEL_ITEM_GATE_N = 34,
		LABEL_ITEM_SSR_CODE = 35
	}

	public enum LabelBoxModes
	{
		Default,
		None
	}

	public enum LabelLineModes
	{
		Default,
		Toggle,
		Hidden
	}

	public enum LabelAnchorPosition
	{
		Top,
		Bottom
	}

	public class LabelContainer
	{
		public class LabelLine
		{
			public List<LabelItem> Items = new List<LabelItem>();

			public string id = "";

			public LabelLineModes Visibility;

			public string SharedId = "";

			public bool Justified;
		}

		public class LabelItem
		{
			public LabelItemTypes type;

			public string unknownType = "";

			public Colours.Identities Colour;

			public Colours.Identities BackColour;

			public Colours.Identities P1Colour;

			public Colours.Identities P2Colour;

			public Colours.Identities P3Colour;

			public Colours.Identities P4Colour;

			public Colours.Identities P1BackColour;

			public Colours.Identities P2BackColour;

			public Colours.Identities P3BackColour;

			public Colours.Identities P4BackColour;

			public MMI.ClickspotTypes LeftClick;

			public MMI.ClickspotTypes MiddleClick;

			public MMI.ClickspotTypes RightClick;

			public string ToggleLineIdLeftClick;

			public string ToggleLineIdMiddleClick;

			public string ToggleLineIdRightClick;

			public int LeftPadding;

			public BorderFlags Border;

			public Colours.Identities BorderColour;

			public Colours.Identities P1BorderColour;

			public Colours.Identities P2BorderColour;

			public Colours.Identities P3BorderColour;

			public Colours.Identities P4BorderColour;

			public bool LeaderLineAnchor;
		}

		public LabelTypes type;

		public LabelBoxModes LabelBoxMode;

		public LabelAnchorPosition LabelAnchorPosition = LabelAnchorPosition.Bottom;

		public List<LabelLine> LabelLines = new List<LabelLine>();

		public int MaxWidth = 11;

		public bool Justified;
	}

	public static bool Loaded = false;

	public static List<LabelContainer> LabelContainers = new List<LabelContainer>();

	public static List<string> TogglableLabelLineIds;

	public static void LoadLabels()
	{
		if (Loaded) return;
        XmlDocument xmlDocument = new XmlDocument();
		try
		{
			xmlDocument.Load(Path.Combine(Profile.DatasetPath, "Labels.xml"));
		}
		catch (Exception ex)
		{
			Errors.Add(new Exception(ex.Message)
			{
				Source = "Labels.xml"
			});
		}
		XmlNodeList elementsByTagName = xmlDocument.GetElementsByTagName("Label");
		for (int i = 0; i < elementsByTagName.Count; i++)
		{
			XmlElement xmlElement = (XmlElement)elementsByTagName[i];
			LabelContainer labelContainer = new LabelContainer();
			labelContainer.type = (LabelTypes)Enum.Parse(typeof(LabelTypes), xmlElement.GetAttribute("Type"));
			labelContainer.MaxWidth = int.Parse(xmlElement.GetAttribute("MaximumWidth"));
			if (xmlElement.HasAttribute("Justified"))
			{
				labelContainer.Justified = bool.Parse(xmlElement.GetAttribute("Justified"));
			}
			if (xmlElement.HasAttribute("LabelRectangle"))
			{
				labelContainer.LabelBoxMode = (LabelBoxModes)Enum.Parse(typeof(LabelBoxModes), xmlElement.GetAttribute("LabelRectangle"));
			}
			if (xmlElement.HasAttribute("LabelAnchorPosition"))
			{
				labelContainer.LabelAnchorPosition = (LabelAnchorPosition)Enum.Parse(typeof(LabelAnchorPosition), xmlElement.GetAttribute("LabelAnchorPosition"));
			}
			foreach (XmlElement item in xmlElement.GetElementsByTagName("DataLine"))
			{
				LabelContainer.LabelLine labelLine = new LabelContainer.LabelLine();
				if (item.GetAttribute("id") != "")
				{
					labelLine.id = item.GetAttribute("id");
				}
				if (item.GetAttribute("SharedWith") != "")
				{
					labelLine.SharedId = item.GetAttribute("SharedWith");
				}
				if (item.GetAttribute("Visibility") != "")
				{
					labelLine.Visibility = (LabelLineModes)Enum.Parse(typeof(LabelLineModes), item.GetAttribute("Visibility"));
				}
				if (item.HasAttribute("Justified"))
				{
					labelLine.Justified = bool.Parse(item.GetAttribute("Justified"));
				}
				foreach (XmlElement item2 in item.GetElementsByTagName("Item"))
				{
					LabelContainer.LabelItem labelItem = new LabelContainer.LabelItem();
					try
					{
						labelItem.type = (LabelItemTypes)Enum.Parse(typeof(LabelItemTypes), item2.GetAttribute("Type"));
					}
					catch
					{
						labelItem.type = LabelItemTypes.UNKNOWN;
						labelItem.unknownType = item2.GetAttribute("Type");
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("Colour")))
					{
						labelItem.Colour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("Colour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("BackgroundColour")))
					{
						labelItem.BackColour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("BackgroundColour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("BorderColour")))
					{
						labelItem.BorderColour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("BorderColour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P1_Colour")))
					{
						labelItem.P1Colour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P1_Colour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P1_BorderColour")))
					{
						labelItem.P1BorderColour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P1_BorderColour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P1_BackgroundColour")))
					{
						labelItem.P1BackColour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P1_BackgroundColour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P2_Colour")))
					{
						labelItem.P2Colour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P2_Colour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P2_BorderColour")))
					{
						labelItem.P1BorderColour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P2_BorderColour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P2_BackgroundColour")))
					{
						labelItem.P2BackColour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P2_BackgroundColour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P3_Colour")))
					{
						labelItem.P3Colour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P3_Colour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P3_BorderColour")))
					{
						labelItem.P1BorderColour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P3_BorderColour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P3_BackgroundColour")))
					{
						labelItem.P3BackColour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P3_BackgroundColour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P4_Colour")))
					{
						labelItem.P4Colour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P4_Colour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P4_BorderColour")))
					{
						labelItem.P1BorderColour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P4_BorderColour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("P4_BackgroundColour")))
					{
						labelItem.P4BackColour = (Colours.Identities)Enum.Parse(typeof(Colours.Identities), item2.GetAttribute("P4_BackgroundColour"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("LeftClick")))
					{
						labelItem.LeftClick = (MMI.ClickspotTypes)Enum.Parse(typeof(MMI.ClickspotTypes), item2.GetAttribute("LeftClick"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("MiddleClick")))
					{
						labelItem.MiddleClick = (MMI.ClickspotTypes)Enum.Parse(typeof(MMI.ClickspotTypes), item2.GetAttribute("MiddleClick"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("RightClick")))
					{
						labelItem.RightClick = (MMI.ClickspotTypes)Enum.Parse(typeof(MMI.ClickspotTypes), item2.GetAttribute("RightClick"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("ToggleLineIdLeftClick")))
					{
						labelItem.ToggleLineIdLeftClick = item2.GetAttribute("ToggleLineIdLeftClick");
					}
					else if (ToggleLineIdRequired(labelItem.LeftClick))
					{
						labelItem.ToggleLineIdLeftClick = GenerateToggleLineId(labelItem.LeftClick);
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("ToggleLineIdMiddleClick")))
					{
						labelItem.ToggleLineIdMiddleClick = item2.GetAttribute("ToggleLineIdMiddleClick");
					}
					else if (ToggleLineIdRequired(labelItem.MiddleClick))
					{
						labelItem.ToggleLineIdMiddleClick = GenerateToggleLineId(labelItem.MiddleClick);
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("ToggleLineIdRightClick")))
					{
						labelItem.ToggleLineIdRightClick = item2.GetAttribute("ToggleLineIdRightClick");
					}
					else if (ToggleLineIdRequired(labelItem.RightClick))
					{
						labelItem.ToggleLineIdRightClick = GenerateToggleLineId(labelItem.RightClick);
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("LeftPadding")))
					{
						labelItem.LeftPadding = int.Parse(item2.GetAttribute("LeftPadding"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("Border")))
					{
						labelItem.Border = (BorderFlags)Enum.Parse(typeof(BorderFlags), item2.GetAttribute("Border"));
					}
					if (!string.IsNullOrEmpty(item2.GetAttribute("LeaderLineAnchor")))
					{
						labelItem.LeaderLineAnchor = bool.Parse(item2.GetAttribute("LeaderLineAnchor"));
					}
					labelLine.Items.Add(labelItem);
				}
				labelContainer.LabelLines.Add(labelLine);
			}
			if (!labelContainer.LabelLines.Exists((LabelContainer.LabelLine l) => l.Items.Exists((LabelContainer.LabelItem item) => item.LeaderLineAnchor)))
			{
				LabelContainer.LabelItem labelItem2 = labelContainer.LabelLines.SelectMany((LabelContainer.LabelLine l) => l.Items).FirstOrDefault((LabelContainer.LabelItem item) => item.type == LabelItemTypes.LABEL_ITEM_ACID);
				if (labelItem2 != null)
				{
					labelItem2.LeaderLineAnchor = true;
				}
			}
			LabelContainers.Add(labelContainer);
		}
		TogglableLabelLineIds = (from l in LabelContainers.SelectMany((LabelContainer l) => l.LabelLines)
			where l.Visibility == LabelLineModes.Toggle
			select l.id).Distinct().ToList();
		Loaded = true;
	}

	private static bool ToggleLineIdRequired(MMI.ClickspotTypes clickspot)
	{
		if (clickspot != MMI.ClickspotTypes.Label_Toggle && clickspot != MMI.ClickspotTypes.Label_Toggle_1 && clickspot != MMI.ClickspotTypes.Label_Toggle_2)
		{
			return clickspot == MMI.ClickspotTypes.Label_Toggle_3;
		}
		return true;
	}

	private static string GenerateToggleLineId(MMI.ClickspotTypes clickspot)
	{
		return clickspot switch
		{
			MMI.ClickspotTypes.Label_Toggle => "TOGGLE", 
			MMI.ClickspotTypes.Label_Toggle_1 => "TOGGLE1", 
			MMI.ClickspotTypes.Label_Toggle_2 => "TOGGLE2", 
			MMI.ClickspotTypes.Label_Toggle_3 => "TOGGLE3", 
			_ => null, 
		};
	}

	public static int FindLabel(LabelTypes type)
	{
		for (int i = 0; i < LabelContainers.Count; i++)
		{
			if (LabelContainers[i].type == type)
			{
				return i;
			}
		}
		return -1;
	}
}

