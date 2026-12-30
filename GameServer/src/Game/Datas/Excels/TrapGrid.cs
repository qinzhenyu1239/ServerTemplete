using System;

using System.Collections;

namespace Game.Datas.Excels {

	[Serializable]
	public class TrapGrid
	{
		public int ID;
		public int Row;
		public int Column;
		public int UnlockOrder;
    public string UnlockCost;
    public string DefaultUnlock;
	}
}
