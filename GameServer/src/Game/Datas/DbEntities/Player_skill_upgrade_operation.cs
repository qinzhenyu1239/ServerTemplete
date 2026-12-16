using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///技能升级经济操作幂等记录
    ///</summary>
    public partial class Player_skill_upgrade_operation
    {
           public Player_skill_upgrade_operation(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:幂等操作ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string operation_id {get;set;}

           /// <summary>
           /// Desc:升级的技能ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int skill_id {get;set;}

           /// <summary>
           /// Desc:请求发起时的技能等级
           /// Default:
           /// Nullable:False
           /// </summary>           
           public ushort expected_level {get;set;}

           /// <summary>
           /// Desc:升级前实际等级
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ushort previous_level {get;set;}

           /// <summary>
           /// Desc:升级后实际等级
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ushort current_level {get;set;}

           /// <summary>
           /// Desc:规范化请求内容的SHA-256
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string request_hash {get;set;}

           /// <summary>
           /// Desc:-1处理中，其他为业务结果码
           /// Default:-1
           /// Nullable:False
           /// </summary>           
           public int result_status {get;set;}

           /// <summary>
           /// Desc:服务端实际扣除的材料快照
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string cost_snapshot_json {get;set;}

           /// <summary>
           /// Desc:首次执行的完整响应快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string response_json {get;set;}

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

           /// <summary>
           /// Desc:技能升级实际材料扣除快照
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string item_changes_json {get;set;}

    }
}
