using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家章节进度
    ///</summary>
    public partial class Player_chapter_progress
    {
           public Player_chapter_progress(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:普通或噩梦章节配置ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int stage_id {get;set;}

           /// <summary>
           /// Desc:历史到达的最高波次
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ushort highest_wave {get;set;}

           /// <summary>
           /// Desc:首次通关时间，NULL表示尚未通关
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? cleared_at {get;set;}

           /// <summary>
           /// Desc:最近进度更新时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime updated_at {get;set;}

    }
}
