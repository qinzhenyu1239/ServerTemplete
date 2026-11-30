using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///关卡战斗请求幂等操作
    ///</summary>
    public partial class Player_stage_battle_operation
    {
           public Player_stage_battle_operation(){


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
           /// Desc:1开始战斗，2结算战斗
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short operation_type {get;set;}

           /// <summary>
           /// Desc:关联的战斗ID，开始操作完成前为0
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long battle_id {get;set;}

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
           /// Nullable:False
           /// </summary>           
           public DateTime completed_at {get;set;}

           /// <summary>
           /// Desc:幂等记录过期时间
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime expires_at {get;set;}

    }
}
