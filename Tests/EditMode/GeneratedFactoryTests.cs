using System;
using GameCore.Kernel;
using NUnit.Framework;

namespace GameCore.Tests
{
    public interface IGenDependency { }

    internal sealed class GenDependency : IGenDependency { }

    internal enum GenMode { Slow = 1, Fast = 2 }

    /// <summary>Top-level types reach the container through generic calls below, so the source generator emits factories for them.</summary>
    internal sealed class GenService
    {
        public readonly IGenDependency Dependency;
        public readonly int Retries;
        public readonly string Label;
        public readonly float Scale;
        public readonly GenMode Mode;
        public readonly IDisposable Optional;

        public GenService() { Retries = -1; }

        public GenService(IGenDependency dependency, int retries = 3, string label = "hi", float scale = 1.5f, GenMode mode = GenMode.Fast, IDisposable optional = null)
        {
            Dependency = dependency;
            Retries = retries;
            Label = label;
            Scale = scale;
            Mode = mode;
            Optional = optional;
        }
    }

    internal sealed class GenNeedsMissing
    {
        public GenNeedsMissing(IDisposable missing) { }
    }

    internal sealed class GenCreatedOnly
    {
        public readonly IGenDependency Dependency;
        public GenCreatedOnly(IGenDependency dependency) { Dependency = dependency; }
    }

    public sealed class GeneratedFactoryTests
    {
        private sealed class PrivateNested
        {
            public readonly IGenDependency Dependency;
            public PrivateNested(IGenDependency dependency) { Dependency = dependency; }
        }

        [Test]
        public void Generator_EmitsFactories_ForTypesPassedToRegisterAndCreate()
        {
            Assert.IsTrue(GeneratedFactories.IsRegistered(typeof(GenDependency)), "Register<TContract, TImpl>() should produce a factory for TImpl.");
            Assert.IsTrue(GeneratedFactories.IsRegistered(typeof(GenService)), "Register<T>() should produce a factory.");
            Assert.IsTrue(GeneratedFactories.IsRegistered(typeof(GenCreatedOnly)), "Create<T>() should produce a factory.");
            Assert.IsTrue(GeneratedFactories.IsRegistered(typeof(GenNeedsMissing)));
        }

        [Test]
        public void GeneratedFactory_PicksLongestConstructor_InjectsServices_AndKeepsDefaultValues()
        {
            using var container = new ServiceContainer();
            container.Register<IGenDependency, GenDependency>();
            container.Register<GenService>();

            var service = container.Resolve<GenService>();

            Assert.IsInstanceOf<GenDependency>(service.Dependency);
            Assert.AreSame(container.Resolve<IGenDependency>(), service.Dependency);
            Assert.AreEqual(3, service.Retries);
            Assert.AreEqual("hi", service.Label);
            Assert.AreEqual(1.5f, service.Scale);
            Assert.AreEqual(GenMode.Fast, service.Mode);
            Assert.IsNull(service.Optional);
        }

        [Test]
        public void GeneratedFactory_ReportsAMissingDependency_LikeTheReflectionPath()
        {
            using var container = new ServiceContainer();
            container.Register<GenNeedsMissing>();

            var ex = Assert.Throws<InvalidOperationException>(() => container.Resolve<GenNeedsMissing>());
            StringAssert.Contains("Cannot auto-wire parameter 'missing'", ex.Message);
            StringAssert.Contains("GenNeedsMissing", ex.Message);
        }

        [Test]
        public void Create_UsesTheGeneratedFactory_AndReturnsANewInstanceEachTime()
        {
            using var container = new ServiceContainer();
            container.Register<IGenDependency, GenDependency>();

            var a = container.Create<GenCreatedOnly>();
            var b = container.Create<GenCreatedOnly>();

            Assert.AreNotSame(a, b);
            Assert.AreSame(a.Dependency, b.Dependency);
        }

        [Test]
        public void PrivateNestedType_HasNoGeneratedFactory_AndStillWorksThroughReflection()
        {
            using var container = new ServiceContainer();
            container.Register<IGenDependency, GenDependency>();
            container.Register<PrivateNested>();

            Assert.IsFalse(GeneratedFactories.IsRegistered(typeof(PrivateNested)), "Generated code cannot name a private nested type.");
            Assert.IsNotNull(container.Resolve<PrivateNested>().Dependency);
        }

        [Test]
        public void ManualRegistration_Wins_WhenRegisteredAgain()
        {
            var marker = new GenDependency();
            GeneratedFactories.Register(typeof(ManuallyRegistered), _ => new ManuallyRegistered(marker));
            using var container = new ServiceContainer();

            Assert.AreSame(marker, container.Create<ManuallyRegistered>().Dependency);
        }
    }

    internal sealed class ManuallyRegistered
    {
        public readonly IGenDependency Dependency;
        public ManuallyRegistered(IGenDependency dependency) { Dependency = dependency; }
    }
}
