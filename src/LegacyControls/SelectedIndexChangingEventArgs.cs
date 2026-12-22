using System;

namespace VATSYSControls;

public class SelectedIndexChangingEventArgs : EventArgs
{
	public readonly int Index;

	public bool Cancel;

	public SelectedIndexChangingEventArgs(int index)
	{
		Index = index;
	}
}
