using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///装备分解幂等操作
    ///</summary>
    public partial class Player_equipment_decompose_operation
    {
           public Player_equipment_decompose_operation(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:客户端幂等操作ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string operation_id {get;set;}

           /// <summary>
           /// Desc:分解的Item配置表ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int item_id {get;set;}

           /// <summary>
           /// Desc:-1处理中，其他为领域结果
           /// Default:-1
           /// Nullable:False
           /// </summary>           
           public int result_status {get;set;}

           /// <summary>
           /// Desc:幂等响应快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string response_json {get;set;}

           /// <summary>
           /// Desc:分解装备扣除快照（发奖前）
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string item_changes_json {get;set;}

           /// <summary>
           /// Desc:
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime created_at {get;set;}

           /// <summary>
           /// Desc:
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? completed_at {get;set;}

           /// <summary>
           /// Desc:
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime expires_at {get;set;}

    }
}
