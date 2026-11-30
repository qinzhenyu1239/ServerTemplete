using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家商店商品限购状态
    ///</summary>
    public partial class Player_shop_product_state
    {
           public Player_shop_product_state(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:Shop配置ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int product_id {get;set;}

           /// <summary>
           /// Desc:当前限购周期起点（UTC）
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? period_start_utc {get;set;}

           /// <summary>
           /// Desc:当前周期已购数量
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public uint period_purchase_count {get;set;}

           /// <summary>
           /// Desc:终身已购数量
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ulong lifetime_purchase_count {get;set;}

           /// <summary>
           /// Desc:最后购买时间
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? last_purchase_at {get;set;}

           /// <summary>
           /// Desc:更新时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime updated_at {get;set;}

    }
}
