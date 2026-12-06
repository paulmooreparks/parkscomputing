using System.Linq;

using ParksComputing.Engine.Pages.Services;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ParksComputing.Engine.UnitTests {
    /// <summary>The Menu page's changes to sitenav.xfer
    /// (Pages/Services/SiteNavDocument.cs): each changes its one entry and
    /// leaves every other byte of the file as it was.</summary>
    [TestClass]
    public class SiteNavDocumentTests {
        private const string Nav = @"<! xfer 1 !>
{
    slug ""home""
    title ""Padma Jairam""
    description ""A counselling psychologist’s site.""
    nav [
        { slug ""home"" title ""Home"" url ""/"" }
        { slug ""about"" title ""About"" }
        </ The practical pages. />
        { slug ""faq"" }
        {
            slug ""articles""
            title ""Thoughts""
            feed true
            nav [
                { slug ""boss-jokes"" title ""Laughing at Boss’ Jokes"" }
                { slug ""just-okay"" title ""It Is Okay to be “Just Okay”"" }
            ]
        }
    ]
    llms [
        { title ""Start here"" nav [ { slug ""contact"" description ""How to get in touch."" } ] }
    ]
}
";

        private static SiteNavDocument Doc(string text = Nav) {
            var doc = SiteNavDocument.Read(text);
            Assert.IsNotNull(doc, "the file should be one the Menu page can change");
            return doc!;
        }

        private static string[] Slugs(string text, string list) =>
            Doc(text).Lists.Single(l => l.Key == list).Entries.Select(e => e.Slug ?? "").ToArray();

        [TestMethod]
        public void Reads_The_Top_List_And_The_List_Inside_An_Entry() {
            var doc = Doc();
            Assert.AreEqual(2, doc.Lists.Count);
            CollectionAssert.AreEqual(new[] { "home", "about", "faq", "articles" }, doc.Lists[0].Entries.Select(e => e.Slug).ToArray());
            Assert.AreEqual("in-3", doc.Lists[1].Key);
            Assert.AreEqual("Thoughts", doc.Lists[1].Title);
            Assert.IsTrue(doc.Lists[1].Feed);
            Assert.AreEqual("It Is Okay to be “Just Okay”", doc.Lists[1].Entries[1].Title);
            Assert.IsTrue(doc.Slugs().Contains("just-okay"));
            Assert.IsFalse(doc.Slugs().Contains("contact"), "the llms groups are not the menu");
        }

        [TestMethod]
        public void Move_Swaps_Two_Entries_And_Nothing_Else() {
            var text = Doc().Move(SiteNavDocument.Top, 1, 1);
            Assert.IsNotNull(text);
            CollectionAssert.AreEqual(new[] { "home", "faq", "about", "articles" }, Slugs(text!, SiteNavDocument.Top));
            StringAssert.Contains(text, "</ The practical pages. />");
            StringAssert.Contains(text, "{ title \"Start here\" nav [ { slug \"contact\" description \"How to get in touch.\" } ] }");
            StringAssert.Contains(text, "description \"A counselling psychologist’s site.\"");
            // Moving it back gives the same text as moving nothing: two
            // moves of the same pair undo each other.
            var back = Doc(text!).Move(SiteNavDocument.Top, 2, -1);
            var twice = Doc(Doc(back!).Move(SiteNavDocument.Top, 1, 1)!).Move(SiteNavDocument.Top, 2, -1);
            Assert.AreEqual(back, twice);
            CollectionAssert.AreEqual(new[] { "home", "about", "faq", "articles" }, Slugs(back!, SiteNavDocument.Top));
            Assert.IsNull(Doc().Move(SiteNavDocument.Top, 0, -1), "the first entry cannot go up");
            Assert.IsNull(Doc().Move(SiteNavDocument.Top, 3, 1), "the last entry cannot go down");
        }

        [TestMethod]
        public void Move_Works_Inside_An_Entrys_List() {
            var text = Doc().Move("in-3", 0, 1);
            Assert.IsNotNull(text);
            CollectionAssert.AreEqual(new[] { "just-okay", "boss-jokes" }, Slugs(text!, "in-3"));
            CollectionAssert.AreEqual(new[] { "home", "about", "faq", "articles" }, Slugs(text!, SiteNavDocument.Top));
        }

        [TestMethod]
        public void Rename_Replaces_A_Title_Or_Adds_One() {
            var text = Doc().Rename(SiteNavDocument.Top, 1, "  About “Padma”  ");
            Assert.IsNotNull(text);
            Assert.AreEqual("About “Padma”", Doc(text!).Lists[0].Entries[1].Title);
            var added = Doc().Rename(SiteNavDocument.Top, 2, "Questions");
            Assert.IsNotNull(added);
            Assert.AreEqual("Questions", Doc(added!).Lists[0].Entries[2].Title);
            StringAssert.Contains(added, "{ slug \"faq\" title \"Questions\" }");
            var quoted = Doc().Rename("in-3", 0, "The \"right\" time");
            Assert.IsNotNull(quoted);
            Assert.AreEqual("The \"right\" time", Doc(quoted!).Lists[1].Entries[0].Title);
            Assert.IsNull(Doc().Rename(SiteNavDocument.Top, 1, "   "));
            Assert.IsNull(Doc().Rename(SiteNavDocument.Top, 1, new string('x', SiteNavDocument.MaxTitle + 1)));
        }

        [TestMethod]
        public void Remove_Takes_One_Entry_Out_But_Never_An_Entry_With_A_List() {
            var text = Doc().Remove(SiteNavDocument.Top, 1);
            Assert.IsNotNull(text);
            CollectionAssert.AreEqual(new[] { "home", "faq", "articles" }, Slugs(text!, SiteNavDocument.Top));
            CollectionAssert.AreEqual(new[] { "boss-jokes", "just-okay" }, Slugs(text!, "in-2"));
            Assert.IsNull(Doc().Remove(SiteNavDocument.Top, 3), "Thoughts holds the articles");
            Assert.IsNull(Doc().Remove(SiteNavDocument.Top, 9));
        }

        [TestMethod]
        public void Add_Puts_A_Page_Last_Or_First_In_A_Feed() {
            var top = Doc().Add(SiteNavDocument.Top, "contact", "Contact");
            Assert.IsNotNull(top);
            CollectionAssert.AreEqual(new[] { "home", "about", "faq", "articles", "contact" }, Slugs(top!, SiteNavDocument.Top));
            StringAssert.Contains(top, "        { slug \"contact\" title \"Contact\" }");
            var feed = Doc().Add("in-3", "new-article", "A New Article");
            Assert.IsNotNull(feed);
            CollectionAssert.AreEqual(new[] { "new-article", "boss-jokes", "just-okay" }, Slugs(feed!, "in-3"));
            Assert.IsNull(Doc().Add(SiteNavDocument.Top, "about", "About again"), "a page is in the menu once");
            Assert.IsNull(Doc().Add(SiteNavDocument.Top, "../etc", "No"));
            Assert.IsNull(Doc().Add("in-0", "contact", "Contact"), "Home has no list");
        }

        [TestMethod]
        public void A_File_It_Cannot_Change_Safely_Is_Refused() {
            Assert.IsNull(SiteNavDocument.Read("{ slug \"home\" nav [ { slug \"a\" "));
            Assert.IsNull(SiteNavDocument.Read("{ slug \"home\" }"));
            Assert.IsNull(SiteNavDocument.Read("{ slug \"home\" nav [ \"about\" ] }"));
        }
    }
}
