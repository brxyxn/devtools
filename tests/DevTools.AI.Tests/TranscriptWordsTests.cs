using DevTools.AI.Voice;

namespace DevTools.AI.Tests;

public class TranscriptWordsTests
{
    [Fact]
    public void Tokens_join_into_words_and_one_unsure_token_marks_the_whole_word()
    {
        var words = TranscriptWords.FromTokens(
        [
            ("[_BEG_]", 1f), ("<|en|>", 1f),
            (" started", 0.95f), (" PAY", 0.9f), ("-", 0.8f), ("14", 0.3f), ("23", 0.9f), (",", 0.9f), (" call", 0.99f), (" Ana", 0.4f),
        ], WhisperTranscriber.LowConfidence);

        Assert.Equal(["started", "PAY-1423,", "call", "Ana"], words.Select(w => w.Text));
        Assert.Equal([false, true, false, true], words.Select(w => w.LowConfidence));
    }
}
