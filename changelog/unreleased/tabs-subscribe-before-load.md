type: fix

The CRM, ERP, eCommerce, Customer Portal and Data Warehouse tabs now subscribe to their connector (and the ERP tab starts its clock) before loading, so a tab closed while it is still loading no longer stays subscribed to the shared connector.
