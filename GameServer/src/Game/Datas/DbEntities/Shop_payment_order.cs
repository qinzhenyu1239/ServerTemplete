using System;

namespace Game.Datas.DBEntities
{
    public sealed class Shop_payment_order
    {
        public long id { get; set; }
        public long player_id { get; set; }
        public int product_id { get; set; }
        public string payment_product_key { get; set; }
        public string channel { get; set; }
        public string external_product_id { get; set; }
        public string provider_order_id { get; set; }
        public string receipt_hash { get; set; }
        public byte status { get; set; }
        public long amount_minor { get; set; }
        public string currency_code { get; set; }
        public string reward_json { get; set; }
        public DateTime created_at { get; set; }
        public DateTime? paid_at { get; set; }
        public DateTime? granted_at { get; set; }
        public DateTime updated_at { get; set; }
    }
}
