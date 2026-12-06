using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ParksComputing.Engine.Pages.Services;

namespace ParksComputing.Engine.UnitTests;

[TestClass]
public class FaqDataTests {
    private const string Page = @"Here are some questions. This opening is no answer.

## What is the difference between you and a psychiatrist?

{.wp-list}
- A psychiatrist can prescribe **medication**.
- I use talk therapy.

## What are your fees? {#fees}

My fees are on the [fees page](/fees/). The first call
is free.

I do not want cost to be the reason you go without support.

## A heading with nothing under it

## How do I book?

### By phone

Call me at `+65 0000 0000`.

![A phone](/images/phone.png)

{{form:contact}}

<div class=""consult-note"">
<p>Request a consultation</p>
</div>
";

    [TestMethod]
    public void EachSecondLevelHeadingIsAQuestionAndTheTextUnderItIsItsAnswer() {
        var items = FaqData.From(Page);
        CollectionAssert.AreEqual(
            new[] { "What is the difference between you and a psychiatrist?", "What are your fees?", "How do I book?" },
            items.Select(i => i.Question).ToArray());
        Assert.AreEqual("A psychiatrist can prescribe medication. I use talk therapy.", items[0].Answer);
        Assert.AreEqual("My fees are on the fees page. The first call is free. I do not want cost to be the reason you go without support.", items[1].Answer);
    }

    [TestMethod]
    public void AnAnswerLeavesOutRawHtmlPicturesAndShortcodes() {
        var answer = FaqData.From(Page).Last().Answer;
        Assert.AreEqual("By phone Call me at +65 0000 0000.", answer);
    }

    [TestMethod]
    public void APageWithNoSecondLevelHeadingsHasNoQuestions() {
        Assert.AreEqual(0, FaqData.From("# Title\n\nJust words.\n\n### Small heading\n\nMore words.\n").Count);
        Assert.AreEqual(0, FaqData.From("").Count);
    }
}
