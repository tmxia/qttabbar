using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QTTabBarLib;

namespace QTTabBar.Tests {
    // Regression guard: LoadAssembly returns null for assemblies it cannot use, and one
    // such null used to reach "asm.PluginInformations" inside RefreshPlugins. That threw a
    // NullReferenceException on the options dialog thread and the dialog never appeared.
    [TestClass]
    public class PluginManagerTests {
        [TestMethod]
        public void RemoveNullAssemblies_DropsNullEntries() {
            var source = new List<PluginAssembly> { null, null };
            Assert.AreEqual(0, PluginManager.RemoveNullAssemblies(source).Count);
        }

        [TestMethod]
        public void RemoveNullAssemblies_KeepsLoadedAssemblies() {
            var source = new List<PluginAssembly> { null };
            List<PluginAssembly> result = PluginManager.RemoveNullAssemblies(source);
            Assert.IsNotNull(result);
            foreach(PluginAssembly pa in result) {
                Assert.IsNotNull(pa);
            }
        }

        [TestMethod]
        public void RemoveNullAssemblies_NullSourceYieldsEmptyList() {
            Assert.AreEqual(0, PluginManager.RemoveNullAssemblies(null).Count);
        }
    }
}
