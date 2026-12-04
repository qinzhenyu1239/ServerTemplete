using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家爬塔赛季继承与邮件补偿记录
    ///</summary>
    public partial class Player_tower_season_transition
    {
           public Player_tower_season_transition(){


           }
           /// <summary>
           /// Desc:继承记录ID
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
           /// Desc:来源赛季ID，无上一赛季时为空
           /// Default:
           /// Nullable:True
           /// </summary>           
           public int? source_season_id {get;set;}

           /// <summary>
           /// Desc:目标赛季ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int target_season_id {get;set;}

           /// <summary>
           /// Desc:来源赛季冻结最高层
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int source_highest_floor {get;set;}

           /// <summary>
           /// Desc:目标赛季继承层数
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int inherited_floor {get;set;}

           /// <summary>
           /// Desc:按道具ID汇总的继承奖励JSON快照
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string reward_snapshot {get;set;}

           /// <summary>
           /// Desc:0无需邮件，1待发送，2已发送
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public byte mail_status {get;set;}

           /// <summary>
           /// Desc:继承奖励邮件ID
           /// Default:
           /// Nullable:True
           /// </summary>           
           public long? mail_id {get;set;}

           /// <summary>
           /// Desc:创建时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime created_at {get;set;}

           /// <summary>
           /// Desc:更新时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime updated_at {get;set;}

    }
}
