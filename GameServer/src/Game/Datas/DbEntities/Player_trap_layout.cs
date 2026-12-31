using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家陷阱上阵布局
    ///</summary>
    public partial class Player_trap_layout
    {
           public Player_trap_layout(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>
           public long player_id {get;set;}

           /// <summary>
           /// Desc:陷阱及占用格子列表，空布局为 []
           /// Default:
           /// Nullable:False
           /// </summary>
           public string placements_json {get;set;}

           /// <summary>
           /// Desc:额外已解锁的 TrapGrid.ID 列表，NULL 继承旧布局占格
           /// Default:
           /// Nullable:True
           /// </summary>
           public string unlocked_cell_ids_json {get;set;}

           /// <summary>
           /// Desc:布局版本号
           /// Default:0
           /// Nullable:False
           /// </summary>
           public ulong version {get;set;}

           /// <summary>
           /// Desc:
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>
           public DateTime updated_at {get;set;}

    }
}
