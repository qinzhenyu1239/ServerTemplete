using System;

namespace Game.Datas.DBEntities
{
    public sealed class Player_shop_purchase_record
    {
        public long id { get; set; }
        public long player_id { get; set; }
        public string operation_id { get; set; }
        public int product_id { get; set; }
        public int purchase_count { get; set; }
        public byte shop_type { get; set; }
        public byte pay_type { get; set; }
        public int cost_item_id { get; set; }
        public long cost_quantity { get; set; }
        public long payment_order_id { get; set; }
        public string reward_json { get; set; }
        public DateTime purchased_at { get; set; }
    }
}
