using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///天赋保存经济操作幂等记录
    ///</summary>
    public partial class Player_talent_operation
    {
           public Player_talent_operation(){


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
           /// Desc:本次保存的TalentTree.Season
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int season_id {get;set;}

           /// <summary>
           /// Desc:规范化请求内容的SHA-256
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string request_hash {get;set;}

           /// <summary>
           /// Desc:-1处理中，其他为领域结果
           /// Default:-1
           /// Nullable:False
           /// </summary>           
           public int result_status {get;set;}

           /// <summary>
           /// Desc:首次执行的响应快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string response_json {get;set;}

           /// <summary>
           /// Desc:天赋点变动快照（负数扣除，正数返还）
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
