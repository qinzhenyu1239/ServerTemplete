using System;

namespace Game.Datas.Excels
{
    [Serializable]
    public class Shop
    {
        public int ID;
        public int ShopType;
        public string Text_CN;
        public int Task_Type;
        public int task_value;
        public int is_show;
        public int show_currency_id;
        public string open_time;
        public string close_time;
        public int SecondShop;
        public int RefreshTime;
        public string Product_name;
        public string Product_picture;
        public string Item;
        public int PayType;
        public int cost_item_id;
        public long original_cost_quantity;
        public int discount_basis_points;
        public int is_limit;
        public int limit_count;
        public int lifetime_limit_count;
        public int product_sort;
        public string product_desc;
        public int Item_status;
        public string payment_product_key;
    }
}
