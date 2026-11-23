using System;

namespace Game.Datas.DBEntities
{
    /// <summary>玩家六类装备槽及槽位等级。</summary>
    public partial class Player_equipment_slot
    {
        public long player_id { get; set; }
        public byte slot_type { get; set; }
        public byte slot_level { get; set; }
        public int? equipped_item_id { get; set; }
        public DateTime created_at { get; set; }
        public DateTime updated_at { get; set; }
    }
}
