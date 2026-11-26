using System;

namespace Game.Datas.DBEntities
{
    public sealed class Player_gem_slot
    {
        public long player_id { get; set; }
        public byte equip_type { get; set; }
        public byte slot_index { get; set; }
        public long gem_item_id { get; set; }
        public DateTime created_at { get; set; }
        public DateTime updated_at { get; set; }
    }
}
