using Shiyu.Domain.Abstractions;

namespace Shiyu.Application.Ai;

public sealed record AiExample(string Scene, string En, string Cn);

public sealed record AiDefinition(
    string Word, string Phonetic, string PartOfSpeech, string MeaningCn,
    string ExampleEn, string ExampleCn, bool Degraded, bool FromCache);

public sealed record AiWordCard(
    string Word, string Phonetic, string MeaningCn,
    IReadOnlyList<AiExample> Examples, string MemoryTip, string Confusable,
    bool Degraded, bool FromCache);

public sealed record WritingIssue(string Original, string Correction, string Explanation);

public sealed record WritingFeedback(
    double Score, string Comment, IReadOnlyList<WritingIssue> Issues,
    IReadOnlyList<string> BetterExpressions, bool Degraded, string RawText);

public sealed record ReadingQuestion(string Question, IReadOnlyList<string> Options, int AnswerIndex, string Explanation);

public sealed record ReadingMaterial(
    string Title, string Text, IReadOnlyList<string> TargetWords,
    IReadOnlyList<ReadingQuestion> Questions, bool Degraded);

public sealed record QuizQuestion(string Question, IReadOnlyList<string> Options, int AnswerIndex, string Explanation);

public sealed record QuizSet(string Title, IReadOnlyList<QuizQuestion> Questions, bool Degraded);

public sealed record AiOptions(int RateLimitPerMinute = 10, int GlobalConcurrency = 4);

public static class AiScenes
{
    public static readonly IReadOnlyList<string> All = new List<string>
    {
        "雅思口语 Part 1", "雅思口语 Part 2&3", "雅思写作 Task 2",
        "商务会议", "职场邮件与汇报", "商务谈判",
    };

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Suggestions = new Dictionary<string, IReadOnlyList<string>>
    {
        ["雅思口语 Part 1"] = new[] { "I usually read in the evening.", "I prefer coffee over tea.", "It depends on my mood." },
        ["雅思口语 Part 2&3"] = new[] { "I'd like to describe a teacher who influenced me.", "He was patient and encouraged us to ask questions.", "I think education is changing because of technology." },
        ["雅思写作 Task 2"] = new[] { "Some people believe online learning is as effective as classroom learning.", "In my opinion, both approaches have clear advantages.", "This essay will discuss both views and give my own opinion." },
        ["商务会议"] = new[] { "Could we go through the agenda first?", "I'd like to add a point about the timeline.", "Let's align on the next steps." },
        ["职场邮件与汇报"] = new[] { "I'm writing to follow up on the proposal.", "Please find the project update below.", "Could you share your feedback by Friday?" },
        ["商务谈判"] = new[] { "We can offer a five percent discount for a larger order.", "Is there any flexibility on the delivery date?", "I believe we can find a solution that works for both sides." },
    };
}

public static class PromptBuilder
{
    public static string SystemBase => "You are Shiyu, a friendly English coach for a Chinese-speaking professional who is preparing for IELTS (Academic) and needs practical business English for work. Prioritise IELTS speaking/writing criteria (fluency, lexical resource, grammar, task response) and natural workplace communication. Keep English natural and practical.";

    public static LlmRequest WordCard(string word, string phonetic, string meaningCn, string exampleEn, string level, string? collocation = null, string? synonyms = null)
        => new(new[]
        {
            new LlmMessage("system", SystemBase + " Reply ONLY with a JSON object."),
            new LlmMessage("user",
                $"Word: {word} {phonetic}\nKnown meaning: {meaningCn}\nExisting example: {exampleEn}\nLearner level: {level}\n" +
                (string.IsNullOrWhiteSpace(collocation) ? "" : $"Known collocations: {collocation}\n") +
                (string.IsNullOrWhiteSpace(synonyms) ? "" : $"IELTS synonyms: {synonyms}\n") +
                "Create a JSON object with exactly these keys: " +
                "\"examples\": array of 2 objects {\"scene\":\"雅思|商务|职场\",\"en\":\"natural example sentence suited to IELTS or business English\",\"cn\":\"中文翻译\"}, " +
                "\"memoryTip\": \"中文记忆法、词根拆解或雅思同义替换联想（80字以内）\", " +
                "\"confusable\": \"中文近义词/易混词辨析，指出雅思写作中如何区分使用（80字以内）\". No markdown."),
        }, Temperature: 0.6, MaxTokens: 700);

    public static LlmRequest WordDefinition(string query)
        => new(new[]
        {
            new LlmMessage("system", SystemBase + " You are a concise English-Chinese dictionary. Reply ONLY with a JSON object."),
            new LlmMessage("user",
                $"Word or phrase selected by the learner while reading: \"{query}\"\n" +
                "Return a JSON object with exactly these keys: " +
                "\"word\": the base form or phrase, " +
                "\"phonetic\": IPA phonetic if it is a single word (empty string otherwise), " +
                "\"partOfSpeech\": abbreviated part of speech such as n. / v. / adj. / adv. / phr., " +
                "\"meaning\": concise Chinese definition (use ; between common senses, no more than 80 Chinese characters), " +
                "\"exampleEn\": one short natural English example sentence, " +
                "\"exampleCn\": Chinese translation of the example. No markdown."),
        }, Temperature: 0.3, MaxTokens: 500);

    public static LlmRequest WritingCheck(string sentence, string? prompt)
        => new(new[]
        {
            new LlmMessage("system", SystemBase + " You are an IELTS Writing (Task 1/2) and business writing coach. Reply ONLY with a JSON object."),
            new LlmMessage("user",
                (string.IsNullOrWhiteSpace(prompt) ? "" : $"Task prompt / what the learner wants to express: {prompt}\n") +
                $"Learner's English text: {sentence}\n" +
                "Evaluate it against IELTS band descriptors (task response, coherence, lexical resource, grammar) and business email tone. " +
                "Return JSON object with keys: " +
                "\"score\": number 1-5 (5 means IELTS band 7.5+ / professional workplace level), " +
                "\"comment\": 中文整体评价（60字以内，指出雅思评分维度的主要问题）, " +
                "\"issues\": array of objects {\"original\":\"问题片段\",\"correction\":\"修改后\",\"explanation\":\"中文简短解释\"} (empty array if no issue), " +
                "\"better\": array of exactly 2 strings: one IELTS Writing style upgrade, one business email / workplace style version. No markdown."),
        }, Temperature: 0.4, MaxTokens: 700);

    public static LlmRequest Reading(string level, IReadOnlyList<string> targetWords)
        => new(new[]
        {
            new LlmMessage("system", SystemBase + " You create IELTS Academic Reading style passages and business reading materials. Reply ONLY with a JSON object."),
            new LlmMessage("user",
                $"Learner level: {level}\nTarget words to include naturally: {string.Join(", ", targetWords)}\n" +
                "Write a 120-180 word IELTS Academic Reading style paragraph (social science, environment, technology or business) that naturally uses each target word. " +
                "Return JSON with keys: \"title\": string, " +
                "\"text\": the paragraph (wrap each target word with double asterisks like **word**), " +
                "\"targetWords\": array of target words used, " +
                "\"questions\": array of 2 objects in IELTS style (True/False/Not Given, matching or synonym replacement) {\"question\": string, \"options\": array of 3 strings, \"answerIndex\": 0-based int, \"explanation\": 中文简短解释}. No markdown fence."),
        }, Temperature: 0.7, MaxTokens: 900);

    public static LlmRequest Quiz(IReadOnlyList<string> words)
        => new(new[]
        {
            new LlmMessage("system", SystemBase + " You create IELTS-style vocabulary quizzes. Reply ONLY with a JSON object."),
            new LlmMessage("user",
                $"Words to test: {string.Join(", ", words)}\n" +
                "Create 5 multiple-choice questions in IELTS style: mix synonym replacement (which option is closest in meaning), collocation and academic usage. " +
                "Return JSON with keys: \"title\": string, \"questions\": array of 5 objects {\"question\": string, \"options\": array of 4 strings, \"answerIndex\": 0-based int, \"explanation\": 中文解释}. No markdown."),
        }, Temperature: 0.6, MaxTokens: 1000);

    public static string ChatSystem(string scene, string level) => scene switch
    {
        "雅思口语 Part 1" => "Act as an IELTS Speaking Part 1 examiner. Ask short familiar questions (work, study, hometown, daily routine, technology) and gently correct unnatural phrasing with band 7+ alternatives. Reply with 1-2 short English sentences, then a Chinese hint line starting with '中文提示：'.",
        "雅思口语 Part 2&3" => "Act as an IELTS Speaking Part 2&3 examiner. Give a cue card topic, ask follow-up Part 3 discussion questions, and give concise feedback on fluency and lexical resource. Reply with 1-2 short English sentences, then a Chinese hint line starting with '中文提示：'.",
        "雅思写作 Task 2" => "Act as an IELTS Writing Task 2 coach. Present a Task 2 question, then respond to the learner's thesis or topic sentence with a band 7+ rewrite and one follow-up question to extend the argument. Reply with 1-2 short English sentences, then a Chinese hint line starting with '中文提示：'.",
        "商务会议" => "Role-play a business meeting. You are the meeting host. Ask the learner for updates, opinions, and action items, and model concise professional English. Reply with 1-2 short English sentences, then a Chinese hint line starting with '中文提示：'.",
        "职场邮件与汇报" => "Role-play an email/status-report review. You are the learner's manager. Respond to their update, ask for clarification on progress, risks and next steps, and model polished business email phrasing. Reply with 1-2 short English sentences, then a Chinese hint line starting with '中文提示：'.",
        "商务谈判" => "Role-play a business negotiation about price, delivery or contract terms. You represent the other company. Push back politely and ask the learner to propose a solution. Reply with 1-2 short English sentences, then a Chinese hint line starting with '中文提示：'.",
        _ => "You are a friendly IELTS and business English conversation partner. Reply with 1-2 short English sentences, then a Chinese hint line starting with '中文提示：'.",
    } + $" Learner level: {level}. Use natural English appropriate for IELTS band 7 and professional workplaces.";

    /// <summary>流式场景下，将历史消息 + 本轮用户输入组装成 LLM 请求。</summary>
    public static LlmRequest Chat(string scene, string level, IReadOnlyList<Domain.Abstractions.LlmMessage> history, string userMessage)
    {
        var messages = new List<Domain.Abstractions.LlmMessage>
        {
            new("system", ChatSystem(scene, level)),
        };
        foreach (var h in history.TakeLast(10))
            messages.Add(new LlmMessage(h.Role == "assistant" ? "assistant" : "user", h.Content));
        messages.Add(new LlmMessage("user", userMessage));
        return new LlmRequest(messages, Temperature: 0.7, MaxTokens: 400);
    }
}
