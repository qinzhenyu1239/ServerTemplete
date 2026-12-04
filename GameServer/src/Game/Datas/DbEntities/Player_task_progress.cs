using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///角色任务进度
    ///</summary>
    public partial class Player_task_progress
    {
           public Player_task_progress(){


           }
           /// <summary>
           /// Desc:角色ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:1主线，2成就，3每日，4每周，5活动
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short task_category {get;set;}

           /// <summary>
           /// Desc:主线和成就为0，日周任务为周期起点Unix秒，活动为Activity.ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public ulong period_id {get;set;}

           /// <summary>
           /// Desc:刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ulong cycle_start_at {get;set;}

           /// <summary>
           /// Desc:Task.ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int task_id {get;set;}

           /// <summary>
           /// Desc:当前进度
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ulong progress {get;set;}

           /// <summary>
           /// Desc:首次达标时间（UTC）
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? completed_at {get;set;}

           /// <summary>
           /// Desc:进度更新时间（UTC）
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime updated_at {get;set;}

    }
}
