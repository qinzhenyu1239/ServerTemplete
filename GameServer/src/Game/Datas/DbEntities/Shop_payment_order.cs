using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///商店充值订单
    ///</summary>
    public partial class Shop_payment_order
    {
           public Shop_payment_order(){


           }
           /// <summary>
           /// Desc:充值订单ID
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
           /// Desc:Shop配置ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int product_id {get;set;}

           /// <summary>
           /// Desc:充值商品业务键
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string payment_product_key {get;set;}

           /// <summary>
           /// Desc:支付渠道
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string channel {get;set;}

           /// <summary>
           /// Desc:渠道商品ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string external_product_id {get;set;}

           /// <summary>
           /// Desc:渠道订单号
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string provider_order_id {get;set;}

           /// <summary>
           /// Desc:支付凭据哈希
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string receipt_hash {get;set;}

           /// <summary>
           /// Desc:0待支付1验签中2已支付3已发货4失败5退款
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public short status {get;set;}

           /// <summary>
           /// Desc:支付金额最小货币单位
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ulong amount_minor {get;set;}

           /// <summary>
           /// Desc:ISO 4217货币代码
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string currency_code {get;set;}

           /// <summary>
           /// Desc:订单奖励快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string reward_json {get;set;}

           /// <summary>
           /// Desc:创建时间
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime created_at {get;set;}

           /// <summary>
           /// Desc:支付完成时间
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? paid_at {get;set;}

           /// <summary>
           /// Desc:发货完成时间
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? granted_at {get;set;}

           /// <summary>
           /// Desc:更新时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime updated_at {get;set;}

    }
}
