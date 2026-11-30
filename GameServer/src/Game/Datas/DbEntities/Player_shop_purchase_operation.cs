using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///商店购买请求幂等操作
    ///</summary>
    public partial class Player_shop_purchase_operation
    {
           public Player_shop_purchase_operation(){


           }
           /// <summary>
           /// Desc:操作记录ID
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
           /// Desc:请求参数哈希
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string request_hash {get;set;}

           /// <summary>
           /// Desc:-1处理中，其他值为业务结果码
           /// Default:-1
           /// Nullable:False
           /// </summary>           
           public int result_status {get;set;}

           /// <summary>
           /// Desc:成功后关联的购买流水ID
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long purchase_id {get;set;}

           /// <summary>
           /// Desc:幂等响应快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string response_json {get;set;}

           /// <summary>
           /// Desc:操作创建时间
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime created_at {get;set;}

           /// <summary>
           /// Desc:操作完成时间
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? completed_at {get;set;}

           /// <summary>
           /// Desc:幂等记录过期时间
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime expires_at {get;set;}

    }
}
