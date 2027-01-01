using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.Configuration;

namespace Storage.AWS3.Extensions;
public static class AWS3ConfigurationExtension
{
    public static BasicAWSCredentials GetBasicAWSCredentials(IConfiguration configuration)
    {
        var config = configuration.GetAWSConfigurationOptions();
        var credentials = new BasicAWSCredentials(config.AWSAccessKey, config.AWSSecretKey);
        return credentials;
    }


}
