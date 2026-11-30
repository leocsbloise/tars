namespace Tars.App;

/// <summary>Bitmap 5x7 simples para montar WELCOME com bolinhas.</summary>
internal static class WelcomeGlyph
{
    // Cada letra: 5 colunas × 7 linhas, bit alto = pixel ligado (MSB = topo-esquerda por coluna empacotada em linhas).
    private static readonly string[] Patterns =
    [
        // W
        """
        #...#
        #...#
        #...#
        #.#.#
        #.#.#
        ##.##
        #...#
        """,
        // E
        """
        #####
        #....
        #....
        ####.
        #....
        #....
        #####
        """,
        // L
        """
        #....
        #....
        #....
        #....
        #....
        #....
        #####
        """,
        // C
        """
        .###.
        #...#
        #....
        #....
        #....
        #...#
        .###.
        """,
        // O
        """
        .###.
        #...#
        #...#
        #...#
        #...#
        #...#
        .###.
        """,
        // M
        """
        #...#
        ##.##
        #.#.#
        #.#.#
        #...#
        #...#
        #...#
        """,
        // E
        """
        #####
        #....
        #....
        ####.
        #....
        #....
        #####
        """
    ];

    public static List<(float X, float Y)> SampleTargets(int count, float width, float height)
    {
        var cells = new List<(int Col, int Row)>();
        const int letterW = 5;
        const int letterH = 7;
        const int gap = 1;
        var totalW = Patterns.Length * letterW + (Patterns.Length - 1) * gap;

        for (var letter = 0; letter < Patterns.Length; letter++)
        {
            var rows = Patterns[letter]
                .Replace("\r", "", StringComparison.Ordinal)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var originCol = letter * (letterW + gap);
            for (var row = 0; row < Math.Min(letterH, rows.Length); row++)
            {
                var line = rows[row].PadRight(letterW);
                for (var col = 0; col < letterW; col++)
                {
                    if (line[col] == '#')
                        cells.Add((originCol + col, row));
                }
            }
        }

        if (cells.Count == 0 || count <= 0)
            return [];

        // Ocupa no máximo 3/4 da tela (largura e altura).
        var maxWordWidth = width * 0.75f;
        var maxWordHeight = height * 0.75f;
        var cellSize = Math.Min(maxWordWidth / totalW, maxWordHeight / letterH);
        var wordWidth = totalW * cellSize;
        var wordHeight = letterH * cellSize;
        var originX = (width - wordWidth) / 2f + cellSize * 0.5f;
        var originY = (height - wordHeight) / 2f + cellSize * 0.5f;

        var lit = cells
            .Select(cell => (
                X: originX + cell.Col * cellSize,
                Y: originY + cell.Row * cellSize))
            .ToList();

        var targets = new List<(float X, float Y)>(count);
        for (var i = 0; i < count; i++)
        {
            var source = lit[i % lit.Count];
            // Jitter leve para preencher quando há mais partículas que pixels.
            var jitter = i / lit.Count;
            var ox = (jitter % 3 - 1) * cellSize * 0.18f;
            var oy = ((jitter / 3) % 3 - 1) * cellSize * 0.18f;
            targets.Add((source.X + ox, source.Y + oy));
        }

        return targets;
    }
}
