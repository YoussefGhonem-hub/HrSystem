using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;

namespace Storage.AWS3.Extensions
{
    public static class S3Extensions
    {
        public static async Task<string?> GetPreSignedUrlAsync(this IConfiguration configuration, string? key)
        {
            try
            {
                if (string.IsNullOrEmpty(key)) return null;
                var options = configuration.GetAWSConfigurationOptions();
                var region = AWS3ConfigurationExtension.GetRgionAWS();
                var credential = AWS3ConfigurationExtension.GetBasicAWSCredentials(configuration);
                var bucketName = options.DefaultBucket;

                using var client = new AmazonS3Client(credential, region);
                var request = new GetPreSignedUrlRequest
                {
                    BucketName = bucketName,
                    Key = key,
                    Expires = DateTime.Now.AddHours(1)
                };

                return client.GetPreSignedURL(request);
            }
            catch
            {
                throw;
            }
        }
    }
}
