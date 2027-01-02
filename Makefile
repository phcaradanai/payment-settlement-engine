# Every target is one command of scripts/pse.sh. On Windows use: scripts/pse.ps1 <target>
targets := up seed smoke verify reconcile-demo fault-demo restore-drill pitr-drill production-drill shop-drill scan test integration e2e bench down
.PHONY: help $(targets)
help:
	@sh scripts/pse.sh help
$(targets):
	@sh scripts/pse.sh $@ $(ARGS)
