using ParksComputing.Engine.Identity;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ParksComputing.Engine.UnitTests {
    /// <summary>What an Admin of a brochure site has of the server's files
    /// (Identity/ServerToolAccess.cs): the pages and the pictures, and
    /// nothing else.</summary>
    [TestClass]
    public class PagesScopeTests {
        private const string Web = ServerFiles.WebRoot;

        [DataTestMethod]
        [DataRow("content/about.md")]
        [DataRow("content/new-page.html")]
        [DataRow("/content/about.md")]
        [DataRow("images/office.webp")]
        [DataRow("images/2021/04/portrait.JPG")]
        public void A_Page_Or_A_Picture_Is_Allowed(string rel) => Assert.IsTrue(PagesScope.Allows(Web, rel, directory: false), rel);

        [DataTestMethod]
        [DataRow("")]
        [DataRow("sitenav.xfer")]
        [DataRow("redirects.txt")]
        [DataRow("css/site.css")]
        [DataRow("js/plausible-init.js")]
        [DataRow("content")]
        [DataRow("images")]
        [DataRow("content/head-section.html")]
        [DataRow("content/footer-section.html")]
        [DataRow("content/llms-section.md")]
        [DataRow("content/script.js")]
        [DataRow("content/drafts/about.md")]
        [DataRow("content/.hidden.md")]
        [DataRow("content/about.md.bak")]
        [DataRow("images/logo.svg")]
        [DataRow("images/run.html")]
        [DataRow("images/.htaccess")]
        [DataRow("images/../sitenav.xfer")]
        [DataRow("Content/about.md")]
        public void Anything_Else_Is_Refused(string rel) => Assert.IsFalse(PagesScope.Allows(Web, rel, directory: false), rel);

        [TestMethod]
        public void Only_The_Web_Root_Is_Theirs() {
            Assert.IsFalse(PagesScope.Allows(ServerFiles.Home, "content/about.md", false));
            Assert.IsFalse(PagesScope.Allows(ServerFiles.Etc, "images/a.png", false));
        }

        [TestMethod]
        public void Folders_Are_Allowed_Only_Under_Images() {
            Assert.IsTrue(PagesScope.Allows(Web, "images/2027", directory: true));
            Assert.IsTrue(PagesScope.Allows(Web, "images/2027/01", directory: true));
            Assert.IsFalse(PagesScope.Allows(Web, "images", directory: true), "the pictures folder itself is not theirs to move or delete");
            Assert.IsFalse(PagesScope.Allows(Web, "content", directory: true));
            Assert.IsFalse(PagesScope.Allows(Web, "content/more", directory: true));
            Assert.IsFalse(PagesScope.Allows(Web, "css", directory: true));
        }

        [TestMethod]
        public void A_Listing_Shows_The_Two_Folders_And_What_Is_Allowed_In_Them() {
            Assert.IsTrue(PagesScope.Shows(Web, "content", true));
            Assert.IsTrue(PagesScope.Shows(Web, "images", true));
            Assert.IsTrue(PagesScope.Shows(Web, "content/about.md", false));
            Assert.IsFalse(PagesScope.Shows(Web, "content/head-section.html", false));
            Assert.IsFalse(PagesScope.Shows(Web, "css", true));
            Assert.IsFalse(PagesScope.Shows(Web, "sitenav.xfer", false));
            Assert.IsFalse(PagesScope.Shows(ServerFiles.Etc, "content", true));
        }
    }
}
