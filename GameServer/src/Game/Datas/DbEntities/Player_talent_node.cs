using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家天赋节点
    ///</summary>
    public partial class Player_talent_node
    {
           public Player_talent_node(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:TalentTree.Season
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int season_id {get;set;}

           /// <summary>
           /// Desc:TalentTree.TreeType
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int tree_type {get;set;}

           /// <summary>
           /// Desc:TalentTree.TreeID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int tree_id {get;set;}

           /// <summary>
           /// Desc:TalentTree.TalentID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int talent_id {get;set;}

           /// <summary>
           /// Desc:节点当前等级，0表示尚未加点
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ushort level {get;set;}

           /// <summary>
           /// Desc:同一玩家同一赛季整套天赋版本
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ulong revision {get;set;}

           /// <summary>
           /// Desc:
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime created_at {get;set;}

           /// <summary>
           /// Desc:
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime updated_at {get;set;}

    }
}
