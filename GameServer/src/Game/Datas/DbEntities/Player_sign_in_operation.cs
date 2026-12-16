using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家签到经济操作幂等记录
    ///</summary>
    public partial class Player_sign_in_operation
    {
           public Player_sign_in_operation(){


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
           /// Desc:客户端幂等操作ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string operation_id {get;set;}

           /// <summary>
           /// Desc:操作类型：1补签，2领取累计奖励
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short operation_type {get;set;}

           /// <summary>
           /// Desc:补签日期或累计奖励配置ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string target_value {get;set;}

           /// <summary>
           /// Desc:规范化请求摘要
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string request_hash {get;set;}

           /// <summary>
           /// Desc:领域结果状态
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
           /// Desc:补签实际扣费快照（发奖前）
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string item_changes_json {get;set;}

           /// <summary>
           /// Desc:创建时间（UTC）
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime created_at {get;set;}

           /// <summary>
           /// Desc:完成时间（UTC）
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? completed_at {get;set;}

    }
}
