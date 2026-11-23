using System;

namespace Game.Datas.DBEntities
{
    public sealed class Player_shop_product_state
    {
        public long player_id { get; set; }
        public int product_id { get; set; }
        public DateTime? period_start_utc { get; set; }
        public int period_purchase_count { get; set; }
        public long lifetime_purchase_count { get; set; }
        public DateTime? last_purchase_at { get; set; }
        public DateTime updated_at { get; set; }
    }
}
