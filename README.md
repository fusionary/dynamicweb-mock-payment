# Fusionary.DynamicWeb.MockPayment

A mock card checkout handler for DynamicWeb 10. **Test only: no money moves.**

It stands in for a real card gateway (it copies the EBizCharge handler's behavior), so a
solution can run checkout end to end on a local machine or a staging server.
