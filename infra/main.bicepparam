using 'main.bicep'

// Personal values stay out of the repository; scripts/ops/infra-what-if.sh fills these variables in.
param sqlAdminLogin = readEnvironmentVariable('INFRA_SQL_ADMIN_LOGIN')
param sqlAdminObjectId = readEnvironmentVariable('INFRA_SQL_ADMIN_OBJECT_ID')
param ownerIpAddress = readEnvironmentVariable('INFRA_OWNER_IP')
param sshPublicKey = readEnvironmentVariable('INFRA_SSH_PUBLIC_KEY')
param alertEmail = readEnvironmentVariable('INFRA_ALERT_EMAIL')
param pipelinePrincipalId = 'bc84f77d-9724-4516-9986-e3ca80729b38'
