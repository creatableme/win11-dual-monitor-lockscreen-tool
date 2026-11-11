namespace DualLockScreen.Core;

/// <summary>把分辨率换算成用户熟悉的比例写法（2560×1600 的 GCD 是 8:5，但用户认知是 16:10）。</summary>
public static class AspectText
{
    public static string Format(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return "未知";
        }

        if ((long)width * 10 == (long)height * 16) return "16:10";
        if ((long)width * 9 == (long)height * 16) return "16:9";
        if ((long)width * 9 == (long)height * 21) return "21:9";
        if ((long)width * 3 == (long)height * 4) return "4:3";

        int gcd = Gcd(width, height);
        return $"{width / gcd}:{height / gcd}";
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }
        return a;
    }
}
