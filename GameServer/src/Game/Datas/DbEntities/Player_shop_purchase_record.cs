using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///商店购买永久流水
    ///</summary>
    public partial class Player_shop_purchase_record
    {
           public Player_shop_purchase_record(){


           }
           /// <summary>
           /// Desc:购买流水ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long id {get;set;}

           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:客户端请求幂等ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string operation_id {get;set;}

           /// <summary>
           /// Desc:Shop配置ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int product_id {get;set;}

           /// <summary>
           /// Desc:购买数量
           /// Default:
           /// Nullable:False
           /// </summary>           
           public uint purchase_count {get;set;}

           /// <summary>
           /// Desc:购买时商店类型快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short shop_type {get;set;}

           /// <summary>
           /// Desc:购买时支付类型快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short pay_type {get;set;}

           /// <summary>
           /// Desc:消耗道具ID快照
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int cost_item_id {get;set;}

           /// <summary>
           /// Desc:实际消耗数量
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ulong cost_quantity {get;set;}

           /// <summary>
           /// Desc:充值订单ID，非充值商品为0
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long payment_order_id {get;set;}

           /// <summary>
           /// Desc:实际发放奖励快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string reward_json {get;set;}

           /// <summary>
           /// Desc:购买完成时间
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime purchased_at {get;set;}

           /// <summary>
           /// Desc:购买扣费快照（发奖前）
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string item_changes_json {get;set;}

           /// <summary>
           /// Desc:实际获得的宝石实例快照
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string gem_instances_json {get;set;}

    }
}
