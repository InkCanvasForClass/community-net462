using System;
using System.Security.Cryptography;
using System.Text;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 计算路径和文稿标识的存档目录哈希。
    /// </summary>
    internal static class HashHelper
    {
        public static string GetCustomPresentationDirectoryName(string documentKey)
        {
            using (var sha256 = SHA256.Create())
                return "custom_" + BitConverter.ToString(sha256.ComputeHash(Encoding.UTF8.GetBytes(documentKey))).Replace("-", "");
        }

        /// <summary>
        /// 对给定路径字符串计算 MD5 哈希，返回前 8 位十六进制字符串。
        /// </summary>
        /// <param name="filePath">文件路径或任意字符串</param>
        /// <returns>8 位十六进制字符串；异常或空输入时返回 "error" 或 "unknown"</returns>
        public static string GetFileHash(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath)) return "unknown";
                using (var md5 = MD5.Create())
                {
                    byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(filePath));
                    return BitConverter.ToString(hash).Replace("-", "").Substring(0, 8);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"计算文件哈希失败: {ex}", LogHelper.LogType.Error);
                return "error";
            }
        }
    }
}
