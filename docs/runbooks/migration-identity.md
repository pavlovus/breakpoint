# A separate identity for database migrations

**Now:** one service connection, `azure-coursesmith-prod`, deploys everything and also applies migrations. Whoever controls it can change the apps, the VM **and** the schema and data of both databases.

**After this runbook:** migrations run as an identity that can do nothing in Azure but sign in, and the deploying identity has no access to the databases (ADR-063). The web apps never had the right to change the schema.

Nothing breaks between the steps: until step 3 the pipeline keeps using the old identity.

## Steps

1. **Create the service connection.** Azure DevOps → Project settings → Service connections → New → Azure Resource Manager → *App registration (automatic)* with *workload identity federation*. Scope: resource group `rg-coursesmith-prod`. Name: `azure-breakpoint-migrations`. Don't tick "Grant access permission to all pipelines".
2. **Reduce its Azure role.** The wizard makes it Contributor. It needs a role only so that `az login` finds the subscription, and Reader is enough. Take the object id from Entra → *Enterprise applications*.

   ```bash
   RG=$(az group show -n rg-coursesmith-prod --query id -o tsv)
   az role assignment create --assignee-object-id <object id> --assignee-principal-type ServicePrincipal --role Reader --scope "$RG"
   az role assignment delete --assignee <object id> --role Contributor --scope "$RG"
   ```

3. **Give it the databases.** Run step 1 of `scripts/sql/separate-migration-identity.sql` in `breakpoint` and in `slowshop`.
4. **Switch the pipeline.** In `pipelines/azure-pipelines.yml` set `migrationSubscription: azure-breakpoint-migrations`. Merge, and permit the connection when the first run asks.
5. **Check** that "Apply database migrations" passed in that run.
6. **Take the old rights away.** Run step 2 of the script (`DROP USER`) in both databases, then start the pipeline once more.
7. **Record it:** the tables in `FULL_CONTEXT.md` §13.6, and the new Reader assignment in `infra/modules/web.bicep`.

## Going back

Until step 6: set `migrationSubscription` back to `azure-coursesmith-prod`. After step 6: first create the old user again with the statements in `scripts/sql/grant-managed-identity.sql`.
