using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家线性爬塔赛季进度
    ///</summary>
    public partial class Player_tower_progress
    {
           public Player_tower_progress(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:爬塔赛季ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int season_id {get;set;}

           /// <summary>
           /// Desc:已通关的最高层，0表示尚未通关
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int highest_floor {get;set;}

           /// <summary>
           /// Desc:首次达到当前最高层的时间
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? highest_floor_reached_at {get;set;}

           /// <summary>
           /// Desc:乐观锁版本号
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int version {get;set;}

           /// <summary>
           /// Desc:记录创建时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime created_at {get;set;}

           /// <summary>
           /// Desc:最近进度更新时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime updated_at {get;set;}

    }
}
