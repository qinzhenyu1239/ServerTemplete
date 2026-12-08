using System;

using System.Collections;

namespace Game.Datas.Excels {

	[Serializable]
	public class EnemyStageData
	{
		public string ID;
		public string StageID;
		public string Type;
		public string StatsID;
		public string CountMin;
		public string CountMax;
		public string StartTime;
		public string IntervalTime;
		public string RangeType;
	}
}
