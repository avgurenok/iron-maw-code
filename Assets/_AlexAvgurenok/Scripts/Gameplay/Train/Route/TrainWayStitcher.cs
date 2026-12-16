using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Stitches unordered, arbitrarily-flipped point chains (one per rail piece) into
    /// a single continuous ordered polyline. Order and orientation of input pieces
    /// is NOT assumed — this is what makes it safe for a random collider array.
    /// </summary>
    public static class TrainWayStitcher
    {
        public static List<Vector3> Stitch(List<List<Vector3>> pieces)
        {
            var clean = RemoveEmptyPieces(pieces);
            if (clean.Count == 0) return new List<Vector3>();
            if (clean.Count == 1) return clean[0];

            int startPieceIndex = FindChainStartPiece(clean, out bool startReversed);

            var used = new bool[clean.Count];
            var chain = new List<Vector3>(EndOriented(clean[startPieceIndex], startReversed));
            used[startPieceIndex] = true;

            for (int step = 1; step < clean.Count; step++)
                AppendNearestRemainingPiece(clean, used, chain);

            return chain;
        }

        private static List<List<Vector3>> RemoveEmptyPieces(List<List<Vector3>> pieces)
        {
            var clean = new List<List<Vector3>>();
            foreach (var p in pieces)
                if (p != null && p.Count > 0)
                    clean.Add(p);
            return clean;
        }

        /// <summary>
        /// The true start of the whole path is a "dead end" endpoint — the endpoint whose
        /// nearest OTHER piece's endpoint is farthest away, because nothing connects there.
        /// </summary>
        private static int FindChainStartPiece(List<List<Vector3>> pieces, out bool reversed)
        {
            int bestPiece = 0;
            bool bestReversed = false;
            float bestDist = -1f;

            for (int i = 0; i < pieces.Count; i++)
            {
                CheckEndpoint(pieces, i, useStart: true, ref bestDist, ref bestPiece, ref bestReversed);
                CheckEndpoint(pieces, i, useStart: false, ref bestDist, ref bestPiece, ref bestReversed);
            }

            reversed = bestReversed;
            return bestPiece;
        }

        private static void CheckEndpoint(List<List<Vector3>> pieces, int pieceIndex, bool useStart,
            ref float bestDist, ref int bestPiece, ref bool bestReversed)
        {
            Vector3 point = useStart ? pieces[pieceIndex][0] : pieces[pieceIndex][^1];
            float nearest = NearestOtherPieceDistance(pieces, pieceIndex, point);

            if (nearest <= bestDist) return;

            bestDist = nearest;
            bestPiece = pieceIndex;
            // If the FAR endpoint is the dead end, the chain should start at the NEAR endpoint,
            // meaning this piece must be reversed so traversal starts at 'point'.
            bestReversed = !useStart;
        }

        private static float NearestOtherPieceDistance(List<List<Vector3>> pieces, int selfIndex, Vector3 point)
        {
            float best = float.MaxValue;
            for (int j = 0; j < pieces.Count; j++)
            {
                if (j == selfIndex) continue;
                best = Mathf.Min(best, Vector3.Distance(point, pieces[j][0]));
                best = Mathf.Min(best, Vector3.Distance(point, pieces[j][^1]));
            }
            return best;
        }

        private static void AppendNearestRemainingPiece(List<List<Vector3>> pieces, bool[] used, List<Vector3> chain)
        {
            Vector3 tail = chain[^1];
            int bestIndex = -1;
            bool bestFlip = false;
            float bestDist = float.MaxValue;

            for (int j = 0; j < pieces.Count; j++)
            {
                if (used[j]) continue;

                float distToStart = Vector3.Distance(tail, pieces[j][0]);
                float distToEnd = Vector3.Distance(tail, pieces[j][^1]);
                bool flip = distToEnd < distToStart;
                float dist = flip ? distToEnd : distToStart;

                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIndex = j;
                    bestFlip = flip;
                }
            }

            used[bestIndex] = true;
            chain.AddRange(EndOriented(pieces[bestIndex], bestFlip));
        }

        private static List<Vector3> EndOriented(List<Vector3> piece, bool reversed)
        {
            if (!reversed) return piece;

            var copy = new List<Vector3>(piece);
            copy.Reverse();
            return copy;
        }
    }
}