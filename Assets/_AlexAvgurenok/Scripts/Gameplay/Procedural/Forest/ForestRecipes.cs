using UnityEngine;
using static Avgurenok.Gameplay.ForestPiece;

namespace Avgurenok.Gameplay
{
    /// <summary>Fills one patch with a kind of forest (strategy). Emits only; filtering happens in ForestLayout.</summary>
    public interface IForestRecipe
    {
        string Name { get; }
        void Emit(ForestPatch p);
    }

    /// <summary>A quiet wrongness applied on top of a normal recipe: noticed only when someone stops and looks.</summary>
    public interface IForestOddity
    {
        string Name { get; }
        void Apply(ForestPatch p);
    }

    // ---------------------------------------------------------------- normal forest (80 %+ of what anyone sees)

    /// <summary>Base for plain forest: trees from a species table on a jittered grid, undergrowth, grass.</summary>
    public abstract class ForestStandRecipe : IForestRecipe
    {
        public abstract string Name { get; }
        protected abstract float TreeSpacing { get; }
        protected abstract float TreeChance { get; }
        protected virtual float BushChance => 0.25f;
        protected virtual float GrassChance => 0.15f;
        protected abstract (ForestPiece, float)[] Species { get; }

        public virtual void Emit(ForestPatch p)
        {
            p.Scatter(TreeSpacing, TreeChance, pos => p.Add(p.Pick(Species), pos, 0.8f, 1.2f));
            p.Scatter(15f, BushChance, pos => p.Add(p.Pick((Bush, 3f), (BushTall, 1f)), pos));
            p.Scatter(11f, GrassChance, pos => p.Add(Grass, pos, 0.8f, 1.3f));
        }
    }

    public sealed class SpruceForest : ForestStandRecipe
    {
        public override string Name => "Spruce";
        protected override float TreeSpacing => 8.5f;
        protected override float TreeChance => 0.8f;
        protected override (ForestPiece, float)[] Species => new[] { (Spruce, 7f), (YoungSpruce, 2f), (TallSpruce, 1f), (Birch, 0.4f) };
    }

    public sealed class MixedForest : ForestStandRecipe
    {
        public override string Name => "Mixed";
        protected override float TreeSpacing => 9f;
        protected override float TreeChance => 0.75f;
        protected override float BushChance => 0.3f;
        protected override float GrassChance => 0.3f;
        protected override (ForestPiece, float)[] Species => new[] { (Spruce, 4.5f), (Birch, 3.5f), (TallSpruce, 1f), (YoungSpruce, 0.7f), (YoungBirch, 0.5f) };
    }

    public sealed class BirchGrove : ForestStandRecipe
    {
        public override string Name => "Birch";
        protected override float TreeSpacing => 10f;
        protected override float TreeChance => 0.7f;
        protected override float BushChance => 0.3f;
        protected override float GrassChance => 0.45f;
        protected override (ForestPiece, float)[] Species => new[] { (Birch, 7.5f), (YoungBirch, 1.5f), (Spruce, 1f) };
    }

    public sealed class TallStand : ForestStandRecipe
    {
        public override string Name => "TallSpruce";
        protected override float TreeSpacing => 11f;
        protected override float TreeChance => 0.75f;
        protected override float BushChance => 0.1f;
        protected override float GrassChance => 0.1f;
        protected override (ForestPiece, float)[] Species => new[] { (TallSpruce, 8f), (Spruce, 2f), (YoungSpruce, 1.5f) };
    }

    public sealed class Thicket : ForestStandRecipe
    {
        public override string Name => "Thicket";
        protected override float TreeSpacing => 6.5f;
        protected override float TreeChance => 0.6f;
        protected override float BushChance => 0.6f;
        protected override float GrassChance => 0.3f;
        protected override (ForestPiece, float)[] Species => new[] { (YoungSpruce, 4f), (YoungBirch, 3f), (Spruce, 1f) };
    }

    /// <summary>Open snow with grass and a few trees: breathing room between stands.</summary>
    public sealed class Glade : IForestRecipe
    {
        public string Name => "Glade";

        public void Emit(ForestPatch p)
        {
            p.Scatter(7f, 0.5f, pos => p.Add(Grass, pos, 0.8f, 1.4f));
            p.Scatter(13f, 0.3f, pos => p.Add(Bush, pos));
            int trees = p.Rng.Range(1, 4);
            for (int i = 0; i < trees; i++) p.Add(p.Pick((Spruce, 2f), (Birch, 2f), (YoungSpruce, 1f)), p.RandomPoint());
            if (p.Rng.NextFloat() < 0.4f) p.Add(Rock, p.RandomPoint(), 0.6f, 1f);
            if (p.Rng.NextFloat() < 0.5f) p.Add(Pebble, p.RandomPoint());
        }
    }

    /// <summary>Old storm damage: fallen logs, upturned roots, a broken stump. Natural, not uniform.</summary>
    public sealed class Windfall : IForestRecipe
    {
        public string Name => "Windfall";

        public void Emit(ForestPatch p)
        {
            p.Scatter(9f, 0.55f, pos => p.Add(p.Pick((Spruce, 3f), (YoungSpruce, 1f), (Birch, 1f)), pos, 0.8f, 1.2f));
            int logs = p.Rng.Range(2, 5);
            for (int i = 0; i < logs; i++) p.Add(Log, p.RandomPoint(7f));
            int roots = p.Rng.Range(1, 3);
            for (int i = 0; i < roots; i++) p.Add(Root, p.RandomPoint(4f));
            if (p.Rng.NextFloat() < 0.5f) p.Add(Stump, p.RandomPoint());
            if (p.Rng.NextFloat() < 0.35f) p.Add(Debris, p.RandomPoint(6f));
            p.Scatter(10f, 0.25f, pos => p.Add(Bush, pos));
        }
    }

    public sealed class RockyStand : IForestRecipe
    {
        public string Name => "Rocky";

        public void Emit(ForestPatch p)
        {
            int rocks = p.Rng.Range(2, 5);
            for (int i = 0; i < rocks; i++) p.Add(Rock, p.RandomPoint(5f), 0.6f, 1.2f);
            int pebbles = p.Rng.Range(3, 7);
            for (int i = 0; i < pebbles; i++) p.Add(Pebble, p.RandomPoint(), 0.7f, 1.6f);
            p.Scatter(11f, 0.45f, pos => p.Add(p.Pick((Spruce, 3f), (YoungSpruce, 1f)), pos));
            p.Scatter(10f, 0.2f, pos => p.Add(Bush, pos));
        }
    }

    /// <summary>
    /// The hook band overlay: grass and low bushes that hide small loot, rare young trees, pebbles, an old snow fence
    /// along the line. ForestLayout keeps only what lands inside the near band.
    /// </summary>
    public sealed class Trackside : IForestRecipe
    {
        public string Name => "Trackside";

        public void Emit(ForestPatch p)
        {
            p.Scatter(5f, 0.4f, pos => p.Add(Grass, pos, 0.8f, 1.4f));
            p.Scatter(11f, 0.35f, pos => p.Add(Bush, pos, 0.6f, 1f));
            p.Scatter(17f, 0.15f, pos => p.Add(p.Pick((YoungSpruce, 1f), (YoungBirch, 1f)), pos, 0.6f, 1f));
            p.Scatter(15f, 0.1f, pos => p.Add(Pebble, pos));
            if (p.Rng.NextFloat() < 0.04f) p.Add(Planks, p.RandomPoint());

            // Railway snow fence: a few slatted segments parallel to the track, ~12-20 m out.
            if (p.Rng.NextFloat() < 0.12f)
            {
                float distance = p.Rng.Range(12f, 20f);
                Vector2 start = p.Center + p.Across * (p.Track.Distance - distance);
                int segments = p.Rng.Range(3, 8);
                float yaw = Mathf.Atan2(p.Along.x, p.Along.y) * Mathf.Rad2Deg + 90f;
                for (int i = 0; i < segments; i++)
                {
                    // One missing slat panel now and then: old fences rot.
                    if (p.Rng.NextFloat() < 0.15f) continue;
                    p.Add(SnowFence, start + p.Along * (i * 3f), 1f, 1f, yaw: yaw);
                }
            }
        }
    }
}
