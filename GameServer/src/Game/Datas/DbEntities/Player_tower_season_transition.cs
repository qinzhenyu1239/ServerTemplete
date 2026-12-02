using System;

namespace Game.Datas.DBEntities
{
    /// <summary>玩家爬塔赛季继承与邮件补偿记录。</summary>
    public partial class Player_tower_season_transition
    {
        public long id { get; set; }
        public long player_id { get; set; }
        public int? source_season_id { get; set; }
        public int target_season_id { get; set; }
        public int source_highest_floor { get; set; }
        public int inherited_floor { get; set; }
        public string reward_snapshot { get; set; }
        public byte mail_status { get; set; }
        public long? mail_id { get; set; }
        public DateTime created_at { get; set; }
        public DateTime updated_at { get; set; }
    }
}
