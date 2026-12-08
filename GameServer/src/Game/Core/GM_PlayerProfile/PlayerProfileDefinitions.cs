using System;
using System.Linq;
using System.Text;

namespace Game.Core.GM_PlayerProfile
{
    public enum PlayerProfileStatus { Success, NotFound, Failed, InvalidInput }

    public sealed class PlayerBasicInfoSnapshot
    {
        public int BaseLevel { get; init; }
        public long BaseExp { get; init; }
        public long BaseExpToNextLevel { get; init; }
        public int BaseMaxLevel { get; init; }
        public int MainStage { get; init; }
        public int ResonanceLevel { get; init; }
        public int TowerHighestFloor { get; init; }
        public int TowerSeasonId { get; init; }
        public long PlayerId { get; init; }
        public int AvatarId { get; init; }
        public string Name { get; init; }
        public long GuildId { get; init; }
        public long CreateTime { get; init; }
        public int TitleId { get; init; }
        public string Signature { get; init; }
        public int AvatarFrameId { get; init; }
        public int BackgroundId { get; init; }
        public int[] DisplayAchievementIds { get; init; }
        public long[] DisplayCharacterIds { get; init; }
    }

    public enum ProfileField { Avatar = 1, AvatarFrame = 2, Title = 3, Background = 4, Achievements = 5, Characters = 6, Signature = 7, Name = 8 }

    public sealed class PlayerProfileUpdate
    {
        public ProfileField[] Fields { get; init; }
        public int? AvatarId { get; init; }
        public int? AvatarFrameId { get; init; }
        public int? TitleId { get; init; }
        public int? BackgroundId { get; init; }
        public int[] DisplayAchievementIds { get; init; }
        public long[] DisplayCharacterIds { get; init; }
        public string Signature { get; init; }
        public string Name { get; init; }
        public bool Includes(ProfileField field) => Fields?.Contains(field) == true;

        public bool IsValid()
        {
            if (Fields?.Length != 1) return false;
            return Fields[0] switch
            {
                ProfileField.Avatar => AvatarId.HasValue && AvatarId.Value >= 0,
                ProfileField.Name => ValidName(Name?.Trim()),
                _ => false
            };
        }

        private static bool ValidName(string value)
        {
            // The existing player.name column is VARCHAR(128) with MySQL's three-byte UTF-8 charset.
            return !string.IsNullOrEmpty(value) && value.Length <= 128 &&
                !value.Any(character => char.IsControl(character) || char.IsSurrogate(character));
        }
        public static bool ValidSlots(long[] ids, int count) => ids != null && ids.Length == count &&
            ids.All(x => x >= 0) && ids.Where(x => x != 0).Distinct().Count() == ids.Count(x => x != 0);
        public static bool ValidSignature(string value)
        {
            if (value == null) return false;
            int count = 0;
            for (int i = 0; i < value.Length; i++)
            {
                if (char.IsHighSurrogate(value[i]))
                {
                    if (++i >= value.Length || !char.IsLowSurrogate(value[i])) return false;
                }
                else if (char.IsLowSurrogate(value[i])) return false;
                if (++count > 255) return false;
            }
            return true;
        }
    }

    public sealed class PlayerBasicInfoResult
    {
        public PlayerProfileStatus Status { get; init; }
        public PlayerBasicInfoSnapshot Info { get; init; }
    }
}
