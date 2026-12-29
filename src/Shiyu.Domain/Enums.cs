namespace Shiyu.Domain;

public enum ReviewRating
{
    Again = 1,
    Hard = 2,
    Good = 3,
    Easy = 4,
}

public enum WordState
{
    New = 0,
    Learning = 1,
    Relearning = 2,
    Review = 3,
    Mastered = 4,
}

public enum StudyMode
{
    Standard = 0,
    Quick = 1,
    /// <summary>雅思听力专项：听发音拼写单词/短语。</summary>
    Dictation = 2,
    /// <summary>雅思阅读专项：真题例句挖空填空。</summary>
    Cloze = 3,
    /// <summary>雅思阅读考点专项：同义替换四选一。</summary>
    Synonym = 4,
    /// <summary>口语跟读：听示范并朗读目标词/例句。</summary>
    Speaking = 5,
}

public enum SessionStatus
{
    Active = 0,
    Completed = 1,
    Abandoned = 2,
}
